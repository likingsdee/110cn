using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private const uint ChallengeNpc=400001110,ChallengeShop=400000102,ChallengeCurrency=490014021;
    private static readonly uint[] ChallengeProducts=[490014135,490014136];

    private static LocalCommerceCatalog ChallengeCatalog()=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
    {
        ((Dictionary<long,string>)indices["town"])[124]="town/challenge.twn";
        ((Dictionary<long,string>)indices["npc"])[ChallengeNpc]="npc/challenge.npc";
        ((Dictionary<long,string>)indices["itemshop"])[ChallengeShop]="itemshop/challenge.shp";
        ((Dictionary<long,string>)indices["stackable"])[ChallengeCurrency]="stackable/challenge-currency.stk";
        texts["town/challenge.twn"]="[area]\n1 `challenge.map`\n[permission]\n[need level]\n95\n[/permission]\n[/area]\n";
        texts["map/challenge.map"]=$"[NPC]\n{ChallengeNpc} `[right]` 891 159 0\n[/NPC]\n";
        texts["npc/challenge.npc"]=$"[role]\n`[item shop]` {ChallengeShop}\n[/role]\n";
        texts["itemshop/challenge.shp"]=$"[NPC]\n{ChallengeNpc}\n[type]\n`[etc shop]`\n[sell info]\n[tab]\n`event`\n[item list]\n{ChallengeProducts[0]} {ChallengeProducts[1]}\n[/item list]\n[/tab]\n[/sell info]\n";
        texts["stackable/challenge-currency.stk"]="[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stack limit]\n1000\n[usable job]\n`[all]`\n[/usable job]\n";
        foreach(uint id in ChallengeProducts)
        {
            string path=$"stackable/challenge-{id}.stk";
            ((Dictionary<long,string>)indices["stackable"])[id]=path;
            texts[path]=$"[stackable type]\n`[booster]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1\n[booster info]\n[etc]\n1 10 1000 1\n[/etc]\n[/booster info]\n[expiration date]\n`2030-03-19 06:00:00`\n[need material]\n{ChallengeCurrency} 3\n[/need material]\n[purchase limit]\n`account` `accumulate` 2\n[/purchase limit]\n";
        }
    });

    private sealed class ChallengeTemplates(LocalCommerceCatalog catalog,LocalCharacter buyer):ILocalItemTemplates
    {
        private readonly Dictionary<uint,LocalItemTemplate> _templates=ChallengeProducts
            .Select(id=>catalog.ResolveNpc(buyer,ChallengeNpc,ChallengeShop,id).Purchase!)
            .SelectMany(rule=>rule.Payments.Select(p=>p.Template).Append(rule.Product)).DistinctBy(t=>t.TemplateId).ToDictionary(t=>t.TemplateId);
        public LocalItemTemplate? Get(uint id)=>_templates.GetValueOrDefault(id);
    }

    private static async Task ChallengeShopFlow()
    {
        var catalog=ChallengeCatalog();await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await f.Save(f.Account.Selected! with {Level=100});
        var view=f.Account.Selected! with {Town=124,Area=1};
        var templates=new ChallengeTemplates(catalog,view);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(templates.Get(ChallengeCurrency)!,18,Now)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await SelectLobby();
        var saved=f.Account.Selected!;
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(124,1,900,200,5)){SpecialChannelId=66,SelectionGeneration=1};
        LocalCommerceReplay? replay=null;
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,templates,new FoundationExecutor(),clock:()=>Now);
        CommandContext Context(LocalChannelState? scene=null,LocalAccountSnapshot? account=null)
        {
            var context=f.Context(account);var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),scene??channel);
            if(replay is not null)modules=modules.SetItem(typeof(LocalCommerceReplay),replay);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        async Task<LocalCommerceOutcome> Run(LocalNpcBuyCommand request,LocalCommerceStatus status,LocalChannelState? scene=null)
        {
            var effect=await executor.ExecuteAsync(request,Context(scene),default);using var write=effect.Prepared;
            var published=write?.Success??effect;Check.True(write?.Commit() is null);
            var result=(LocalCommerceOutcome)published.Outcome!;Check.Equal(status,result.Result);
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}
            return result;
        }
        var request=new LocalNpcBuyCommand(40,ChallengeProducts[0],1,ChallengeNpc,ChallengeShop);
        var sceneProof=LocalChallengeShopRules.Scene(f.Account,channel,null,null)!;
        var proof=new LocalNpcPurchaseProof(request,Now,0){ChallengeShop=sceneProof};
        var insufficient=f.Assets with {Items=f.Assets.Items.Select(row=>row.Template.TemplateId==ChallengeCurrency?row with {Count=2}:row).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,insufficient,proof,catalog));
        Check.Throws<InvalidDataException>(()=>LocalChallengeShopRules.Buyer(f.Account with {Epoch=f.Account.Epoch+1},sceneProof));
        Check.Throws<InvalidDataException>(()=>LocalChallengeShopRules.Buyer(f.Account with {OwnerGuid=Guid.NewGuid()},sceneProof));
        Check.True(LocalChallengeShopRules.Scene(f.Account,channel,LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Selecting},null) is null);
        Check.True(LocalChallengeShopRules.Scene(f.Account,channel,null,new(f.Account.OwnerGuid,f.Account.Epoch,saved.Id,Guid.NewGuid()){WeiyangChannel=true}) is null);
        var bought=await Run(request,LocalCommerceStatus.Bought);
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(saved.Town,f.Account.Selected!.Town);Check.Equal(saved.Area,f.Account.Selected.Area);
        Check.Equal(15u,f.Assets.Items.Single(r=>r.Template.TemplateId==ChallengeCurrency).Count);
        Check.Equal(1u,f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(request.Template)].Count);
        Check.True(bought.Grants.Single().InstanceId!=Guid.Empty);
        long revision=f.Assets.Revision;await Run(request,LocalCommerceStatus.Replayed);Check.Equal(revision,f.Assets.Revision);
        foreach(var wrong in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {SpecialChannelId=54},channel with {SelectionGeneration=0},
            channel with {Position=channel.Position! with {Area=0}},channel with {Position=channel.Position! with {Town=67}}})
        {
            string before=await f.ReadFactsAsync();await Run(request,LocalCommerceStatus.Rejected,wrong);Check.Equal(before,await f.ReadFactsAsync());
            var counts=await executor.ExecuteAsync(new LocalFateExchangeQueryCommand(ChallengeNpc),Context(wrong),default);
            Check.Equal(LocalFateExchangeQueryStatus.Rejected,((LocalFateExchangeQueryOutcome)counts.Outcome!).Result);
        }
        var query=await executor.ExecuteAsync(new LocalFateExchangeQueryCommand(ChallengeNpc),Context(),default);
        Check.Equal(LocalFateExchangeQueryStatus.Projected,((LocalFateExchangeQueryOutcome)query.Outcome!).Result);
        string original=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER challenge_shop_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='challenge shop rollback'");
        try{await Run(request with {Seq=41,Template=ChallengeProducts[1]},LocalCommerceStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER challenge_shop_failure");}
        Check.Equal(original,await f.ReadFactsAsync());
        await Run(request with {Seq=42},LocalCommerceStatus.Bought);
        await Run(request with {Seq=43},LocalCommerceStatus.Rejected);
        await Run(request with {Seq=44,Template=ChallengeProducts[1]},LocalCommerceStatus.Bought);
        await Run(request with {Seq=45,Template=ChallengeProducts[1]},LocalCommerceStatus.Bought);
        await Run(request with {Seq=46,Template=ChallengeProducts[1]},LocalCommerceStatus.Rejected);
        var committed=f.Assets;await f.Reconnect(Guid.NewGuid());await SelectLobby();replay=null;
        Check.True(LocalItemRules.SameAssets(committed with {Owner=f.Assets.Owner,Epoch=f.Assets.Epoch},f.Assets));
        await Run(request with {Seq=47},LocalCommerceStatus.Rejected);
        Check.Equal(saved.Town,f.Account.Selected!.Town);Check.Equal(saved.Area,f.Account.Selected.Area);

        async Task SelectLobby()
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default);
            write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
    }

    private sealed record ChallengeBootstrapOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelState Channel):IModuleOutcome
    {
        public string Status=>"SyntheticChallengeShop";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,Channel];
    }
    private sealed class ChallengeBootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture=null!;
        public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticChallengeShop"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticChallengeShop",new ChallengeBootstrapOutcome(Fixture.Account,Fixture.Assets,
                    new(LocalChannelKind.SpecialLobby,true,new(124,1,900,200,5)){SpecialChannelId=66,SelectionGeneration=1})))
                :Executor.ExecuteAsync(command,context,token);
    }

    private static async Task ChallengeShopTcp()
    {
        var bootstrap=new ChallengeBootstrap();await using var owner=new GameSession(8,bootstrap);
        var catalog=ChallengeCatalog();await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
        await f.Save(f.Account.Selected! with {Level=100});
        var templates=new ChallengeTemplates(catalog,f.Account.Selected! with {Town=124,Area=1});
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(templates.Get(ChallengeCurrency)!,9,Now)],new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        using(var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
        {write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);}
        bootstrap.Fixture=f;bootstrap.Executor=new LocalCommerceExecutor(f.AssetsStore,catalog,templates,new FoundationExecutor(),clock:()=>Now);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticChallengeShop"));
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalCommerceModule.Routes().Concat(LocalFateExchangeModule.Routes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,707,new PacketWriter().U32(ChallengeNpc).Bytes(),50);
        Check.Bytes(Convert.FromHexString("01000000000000000002000000B705351D00000000B805351D0000000000000000"),
            (await LocalEntryTests.ReadExpected(socket,1,707,50)).Body);
        var body=new PacketWriter().U32(ChallengeProducts[0]).U32(1).U32(ChallengeShop).U32(ChallengeNpc).U8(0).Bytes();
        foreach(ushort sequence in new ushort[]{51,51})
        {
            await LocalEntryTests.Send(socket,21,body,sequence);
            var ack=(await LocalEntryTests.ReadExpected(socket,1,21,sequence)).Body;Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);
            Check.Bytes(Convert.FromHexString("01000000000000000002000000B705351D01000000B805351D0000000000000000"),
                (await LocalEntryTests.ReadExpected(socket,1,707,sequence)).Body);
            Check.Equal((byte)45,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
        }
        var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(6u,saved.Items.Single(row=>row.Template.TemplateId==ChallengeCurrency).Count);
        Check.Equal(1u,saved.CashPurchases[LocalNpcPurchaseRules.Counter(ChallengeProducts[0])].Count);
        Check.Equal(LocalEntryPhase.Selected,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        Check.True(LocalItemRules.SameAssets(saved,await f.AssetsStore.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        await server.StopAsync();
    }
}
