using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class BattlePassExperienceItemTests
{
    private const uint Item=490709596;
    private static readonly DateTimeOffset Now=new(2026,11,12,6,0,0,TimeSpan.Zero);
    private static readonly LocalBattlePassDefinition Season=new(new string('A',64),1,2,3,
        ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,Enumerable.Repeat(1000,100).ToImmutableArray())
        {Schedule=LocalBattlePassSchedule.Permanent};
    private const string RawText="""
        [name]
        `Synthetic Battle Pass experience source`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [stackable type]
        `[waste]` 0
        [expiration date]
        `2030-12-09 06:00:00`
        [action type]
        `[battle pass exp up]` 1000
        [/action type]
        [use action packet]
        1
        [action usable place]
        `[village]` `[seria room]` `[dont use assult]`
        [/action usable place]
        """;
    private static string Text=>RawText.ReplaceLineEndings("\n");
    private static LocalBattlePassExperienceItemDefinition Source=>LocalBattlePassExperienceResources.Parse(Item,Text,new string('B',64));
    private sealed class Catalog:ILocalBattlePassExperienceItemCatalog,ILocalItemTemplates
    {
        public LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint id)=>id==Item?Source:null;
        public LocalItemTemplate? Get(uint id)=>GetBattlePassExperienceItem(id)?.Template;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 38 or 39;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>null;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static readonly Towns TownCatalog=new();
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Battle Pass experience item MySQL source debit account XP rollback proof fences and cold read",Transactions);
        yield return("Battle Pass experience item unknown COMMIT stops owner and cold read distinguishes debit and XP together",UnknownCommit);
        yield return("Battle Pass experience item real TCP507 atomic account XP replay inventory1850 order and reconnect",Tcp);
    }
    private static Task Resources()
    {
        var source=Source;Check.Equal(1000,source.Amount);Check.Equal(Item,source.Template.TemplateId);
        Check.Equal(LocalItemKind.Stackable,source.Template.Kind);Check.True(source.Template.ResourceExpiration>Now.ToUnixTimeSeconds());
        Check.Equal(250,LocalBattlePassExperienceResources.Parse(12,Text.Replace("1000","250",StringComparison.Ordinal),new string('C',64)).Amount);
        Check.True(!LocalQuestTicketResources.IsTicket(Text));
        foreach(string invalid in new[]{Text.Replace("exp up]` 1000","exp up]` 0",StringComparison.Ordinal),
            Text.Replace("exp up]` 1000","exp up]` 1000 1",StringComparison.Ordinal),
            Text.Replace("[use action packet]\n1","[use action packet]\n0",StringComparison.Ordinal),
            Text.Replace("[/action type]","",StringComparison.Ordinal),Text+"\n[unknown source qualification]\n1\n",
            Text+"\n[action type]\n`[battle pass exp up]` 1000\n[/action type]\n"})
            Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceResources.Parse(Item,invalid,new string('B',64)));
        return Task.CompletedTask;
    }
    private static LocalBattlePassExperienceItemPlan Plan(QuestCinematicTests.Fixture f,ushort sequence=279)
        =>LocalBattlePassExperienceItemRules.Plan(f.Account,f.Assets,new(sequence,LocalItemRules.All(f.Assets).Single().Slot,0),
            Source,Season,TownCatalog,Now.ToUnixTimeMilliseconds()) with {Catalog=new Catalog()};
    private static async Task Seed(QuestCinematicTests.Fixture f,uint count)
    {
        ((MySqlStateStore)f.AssetsStore).BindBattlePassDefinition(Season,()=>Now);
        var grant=LocalGiftBoxRules.Grant(Source.Template,count,Now);
        var next=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[grant],new(),preferQuickSlots:false);
        using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Transactions()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,3);
        var before=f.Assets;var account=f.Account;var plan=Plan(f);string facts=await f.ReadFactsAsync();
        Check.Equal(2u,LocalItemRules.All(plan.Assets).Single().Count);Check.Equal(2,plan.Assets.Premium.BattlePass.Level);
        Check.Equal(0,plan.Assets.Premium.BattlePass.Experience);Check.Equal(account.Premium.BattlePass.Claims,plan.Assets.Premium.BattlePass.Claims);
        Check.Equal(1,plan.Assets.Receipts.Count);Check.Equal(before.Items.Single().InstanceId,plan.Assets.Items.Single().InstanceId);
        var roomCharacter=account.Selected! with {Town=38,Area=1};
        var roomAccount=account with {Selected=roomCharacter,Characters=account.Characters.Select(c=>c.Id==roomCharacter.Id?roomCharacter:c).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.Plan(roomAccount,before,plan.Request,
            Source with {Places=["village"]},Season,TownCatalog,plan.UsedAt));
        Check.Equal(2,LocalBattlePassExperienceItemRules.Plan(roomAccount,before,plan.Request,Source,Season,TownCatalog,plan.UsedAt).Assets.Premium.BattlePass.Level);
        foreach(var invalid in new[]{before.Items.Single() with {Attributes=before.Items.Single().Attributes with {Locked=true}},
            before.Items.Single() with {Attributes=before.Items.Single().Attributes with {ExpiresAt=1}}})
            Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.Plan(account,before with {Items=[invalid]},plan.Request,Source,Season,TownCatalog,plan.UsedAt));
        var executor=new LocalBattlePassExecutor(f.AssetsStore,Season,new Catalog(),new FoundationExecutor(),()=>Now,new Catalog(),TownCatalog);
        foreach(IModuleState scene in new IModuleState[]{new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],null),
            new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected!.Id,Guid.NewGuid())})
        {
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(scene.GetType(),scene)}};
            var rejected=await executor.ExecuteAsync(plan.Request,context,default);
            Check.Equal(LocalBattlePassExperienceItemStatus.Rejected,((LocalBattlePassExperienceItemOutcome)rejected.Outcome!).Result);
        }
        foreach(var request in new[]{plan.Request with {List=1},plan.Request with {Action=130},plan.Request with {Reserved=1},plan.Request with {Argument0=1},plan.Request with {Slot=ushort.MaxValue}})
            Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.Plan(account,before,request,Source,Season,TownCatalog,plan.UsedAt));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.Plan(account,before,plan.Request,Source,Season with {Schedule=LocalBattlePassSchedule.Disabled},TownCatalog,plan.UsedAt));
        var max=before.Premium with {BattlePass=new(Season.ResourceHash,Level:100,Experience:500)};
        var maxPlan=LocalBattlePassExperienceItemRules.Plan(account with {Premium=max},before with {Premium=max},plan.Request,Source,Season,TownCatalog,plan.UsedAt);
        Check.Equal(100,maxPlan.Assets.Premium.BattlePass.Level);Check.Equal(1500,maxPlan.Assets.Premium.BattlePass.Experience);
        var overflow=max with {BattlePass=max.BattlePass with {Experience=int.MaxValue}};
        Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.Plan(account with {Premium=overflow},before with {Premium=overflow},plan.Request,Source,Season,TownCatalog,plan.UsedAt));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.ValidatePlan(account,before,plan with {Definition=Source with {Amount=2000}}));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassExperienceItemRules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}}));
        var unrelatedPremium=plan with {Assets=plan.Assets with {Premium=plan.Assets.Premium with {SkillMasterExpiresAt=Now.AddDays(1).ToUnixTimeSeconds()}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,unrelatedPremium,default);});
        Check.Equal(facts,await f.ReadFactsAsync());
        var dated=Season with {Schedule=new(Now.AddSeconds(-1).ToUnixTimeSeconds(),Now.AddSeconds(1).ToUnixTimeSeconds())};
        var expiring=LocalBattlePassExperienceItemRules.Plan(account,before,plan.Request,Source,dated,TownCatalog,plan.UsedAt) with {Catalog=new Catalog()};
        var concrete=(MySqlStateStore)f.AssetsStore;concrete.BindBattlePassDefinition(dated,()=>Now.AddSeconds(1));
        try{await Check.ThrowsAsync<InvalidDataException>(async()=>{using var expired=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,expiring,default);});}
        finally{concrete.BindBattlePassDefinition(Season,()=>Now);}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.AssetsStore.PrepareGameplayChangeAsync(account,before,account.Selected!,plan.Assets,default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_pass_exp BEFORE INSERT ON local_account_battle_pass FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var blocked=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,plan,default);});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_pass_exp");}
        Check.Equal(facts,await f.ReadFactsAsync());
        using(var canceled=new CancellationTokenSource())
        {canceled.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var write=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,plan,canceled.Token);});}
        using(var discarded=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        using(var write=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.True(f.Assets.AccountRevision>before.AccountRevision);Check.True(f.Assets.Revision>before.Revision);
        Check.Equal(2,f.Account.Premium.BattlePass.Level);Check.Equal(2u,f.Assets.Items.Single().Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.AssetsStore.PrepareBattlePassExperienceItemAsync(account,before,plan,default);});
        await FatigueItemTests.ReconnectCold(f,Guid.NewGuid());Check.Equal(2,f.Account.Premium.BattlePass.Level);
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.Equal(1,f.Assets.Receipts.Count);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticPassExpBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticPassExpBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticPassExpBoot",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class Barrier:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,[0x5A]),token);return new("SyntheticBarrier");}
    }
    private static async Task Tcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await Seed(f,2);
        Check.Equal((ushort)65,f.Assets.Items.Single().Slot);
        var executor=new LocalBattlePassExecutor(f.AssetsStore,Season,new Catalog(),new FoundationExecutor(),()=>Now,new Catalog(),TownCatalog);
        await using var owner=new GameSession(8,new Bootstrap(f,executor));await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticPassExpBoot"));
        var routes=LocalBattlePassModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Barrier()),
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),new Barrier())],()=>Season);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] use=Convert.FromHexString("41000000000000F50000000000000000000000");
        await LocalEntryTests.Send(socket,507,use,279);await Projection(true,279,2);
        var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(1u,saved.Items.Single().Count);
        Check.Equal(2,saved.Premium.BattlePass.Level);Check.Equal(1,saved.Receipts.Count);
        await LocalEntryTests.Send(socket,507,use,279);await Projection(false,279,2);
        Check.True(LocalItemRules.SameAssets(saved,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await LocalEntryTests.Send(socket,507,use,280);await Projection(true,280,3);
        saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.True(saved.Items.IsEmpty);Check.Equal(2,saved.Receipts.Count);
        await LocalEntryTests.Send(socket,507,use,280);await Projection(false,280,3);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=saved;
        await FatigueItemTests.ReconnectCold(f,Guid.NewGuid());Check.Equal(3,f.Account.Premium.BattlePass.Level);Check.True(f.Assets.Items.IsEmpty);
        async Task Projection(bool accepted,ushort sequence,int level)
        {
            Check.Bytes(Convert.FromHexString(accepted?"01410000F5000000":"000000410000F5000000"),(await LocalEntryTests.ReadExpected(socket,1,507,sequence)).Body);
            Check.ConsumableSlot((await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body,65,Item,level==2?1u:0u);
            byte[] info=(await LocalEntryTests.ReadExpected(socket,0,1850,sequence)).Body;
            Check.Equal(21,info.Length);Check.Equal((byte)0,info[0]);Check.Equal(level,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(4)));
            Check.True(info.AsSpan(0,4).IndexOfAnyExcept((byte)0)<0);Check.True(info.AsSpan(8).IndexOfAnyExcept((byte)0)<0);
            _=await LocalEntryTests.ReadExpected(socket,0,1852,sequence);
        }
    }
}
