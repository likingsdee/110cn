using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneReconfigurationTests
{
    private static readonly string Hash=new('A',64);
    private const string Resource="[name]\n`Talisman Reconfiguration`\n[grade]\n1\n[rarity]\n3\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[stackable type]\n`[town and dungeon]` 0\n[action type]\n`[change rune type]` 0 0\n[/action type]\n";
    private sealed class Catalog(LocalItemTemplate template):ILocalRuneReconfigurationCatalog
    {
        public LocalItemTemplate? GetSource(uint id)=>id==template.TemplateId?template:null;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RuneReconfigurationBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"RuneReconfigurationBoot"}
                ?ValueTask.FromResult(new CommandEffect("RuneReconfigurationBoot",new Boot(fixture.Account,fixture.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class Fallback:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Fallback"));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Talisman C1818 admitted special and native lobbies preserve durable phase and saved town",ChannelTownExecutor);
        yield return("Talisman reconfiguration consumes one source and changes only the selected camp in core and detail",Rules);
        yield return("Talisman reconfiguration window registers the native request and reads its exact fields",WindowRoute);
        yield return("Talisman reconfiguration updates one bag slot without replacing either inventory",IncrementalPackets);
        yield return("110CN talisman reconfiguration dynamically resolves all change-rune-type sources",Client110DynamicSources);
    }
    private static Task Client110DynamicSources()
    {
        const string client110Item="[name]\n`护石重调器`\n[grade]\n1\n[rarity]\n3\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[town and dungeon]` 0\n[action type]\n`[change rune type]` 0 0\n[/action type]\n";
        var parsed=LocalRuneReconfigurationCatalog.ParseSource(10349186,client110Item,Hash,isClient110:true);
        Check.Equal(10349186u,parsed.TemplateId);
        Check.Equal((ushort)65,parsed.FirstBagSlot);

        string pvfPath=Environment.GetEnvironmentVariable("DNF110_PVF_PATH")??@"C:\Games\110CN\110CN\Script.pvf";
        string? profilePath=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(string.IsNullOrWhiteSpace(profilePath)||!File.Exists(profilePath))
        {
            string candidate=Path.GetFullPath(Path.Combine(Program.Root,"..","artifacts","CloudRelease110","20261125-cloud110","CloudServer110","game","Data","Client110Profile.json"));
            if(File.Exists(candidate))profilePath=candidate;
        }
        if(File.Exists(pvfPath)&&!string.IsNullOrWhiteSpace(profilePath)&&File.Exists(profilePath))
        {
            using var provider=new PvfResourceProvider(pvfPath,profilePath,budgetPolicy:ResourceBudgetPolicy.ForVersion("110"));
            var catalog=new LocalRuneReconfigurationCatalog(provider);
            Check.Equal(3,catalog.Prepare());
            uint[] new110Ids=[10322512,10343591,10347592,10349186,490031770,490032528,490033075,490033816,490711874,490712206,490712652,490713332,490713625];
            foreach(uint id in new110Ids)
            {
                var src=catalog.GetSource(id);
                Check.True(src is not null,$"110CN talisman reconfiguration source {id} must resolve dynamically");
                Check.Equal((ushort)65,src!.FirstBagSlot);
            }
            Check.True(catalog.GetSource(10317419) is null,"Non-reconfiguration material must not resolve as talisman source");
        }
        return Task.CompletedTask;
    }
    private static Task IncrementalPackets()
    {
        var core=new byte[153];core[114]=1;core[115]=2;core[116]=3;
        var row=new LocalSpecialItemView(0,100400002,1,0,core);
        var update=LocalRuneAssetsPackets.BagUpdate(row);
        Check.Equal(156,update.Length);
        Check.Equal((byte)46,update[0]);
        Check.Equal((ushort)1,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
        Check.Equal(row.Slot,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(3)));
        return Task.CompletedTask;
    }
    private static Task WindowRoute()
    {
        var routes=LocalRuneReconfigurationModule.Routes([]).ToDictionary();
        Check.True(routes.ContainsKey(new(TransportKind.Game,PacketDirection.ClientToServer,1,1818)));
        byte[] body=Convert.FromHexString("0102030405060708090A0B0C0D0300939EDD174B00");
        Check.Equal(new LocalTalismanRerollRequest(3,400400019,75),LocalRuneSocketPackets.ReadReroll(body));
        Check.Throws<ProtocolException>(()=>LocalRuneSocketPackets.ReadReroll(body[..^1]));
        Check.Throws<ProtocolException>(()=>LocalRuneSocketPackets.ReadReroll([..body,0]));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Cloud log special lobby talisman reroll preserves scene and both inventories with MySQL rollback",LobbyReroll);
        yield return("Cloud log special lobby mythology transformation preserves scene and receipt with MySQL rollback",MythologyTransformTests.LobbyTransform);
        yield return("Cloud log special lobby mythology Host prepares owned source resources before C1908",MythologyTransformTests.LobbyHostPrepare);
        yield return("Talisman reconfiguration MySQL admitted lobby proof rolls back and cold restores camps without changing saved town",ChannelTownMySql);
        yield return("Actual PVF talisman reconfiguration sources retain exact action and ordinary acquisition",ActualSources);
        yield return("Talisman reconfiguration SQLite transaction rolls back or persists source and both camp representations together",Storage);
        yield return("Native talisman reconfiguration MySQL rolls back both inventories and restores all three camps after restart",NativeMySqlStorage);
    }
    private static Task ActualSources()
    {
        using var configuration=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var catalog=new LocalRuneReconfigurationCatalog(provider);
        Check.Equal(3,catalog.Prepare());
        foreach(uint id in LocalRuneReconfigurationCatalog.SourceIds)
        {
            var source=catalog.GetSource(id);
            Check.True(source is not null);
            Check.Equal((ushort)65,source!.FirstBagSlot);
            Check.Equal((ushort)120,source.LastBagSlot);
        }
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var source=LocalRuneReconfigurationCatalog.ParseSource(10317421,Resource,Hash);
        var catalog=new Catalog(source);var target=RuneEquipmentTests.Item();var account=RuneEquipmentTests.Account(target);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
        var granted=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow));
        var assets=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row with {InstanceId=Guid.NewGuid(),Slot=65}));
        var request=new LocalRuneReconfigurationCommand(507,65,0,0,180,0,1);
        var plan=LocalRuneReconfigurationRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),4);
        var changed=plan.Character.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(4,changed.Rune!.First);Check.Equal(4,changed.Core153[114]);
        Check.Equal(target.Rune!.Second,changed.Rune.Second);Check.Equal(target.Rune.Third,changed.Rune.Third);
        Check.True(target.Core153.Where((_,i)=>i!=114).SequenceEqual(changed.Core153.Where((_,i)=>i!=114)));
        Check.Equal(target.InstanceId,changed.InstanceId);Check.Equal(target.Rune.DetailId,changed.Rune.DetailId);
        Check.Equal(1u,plan.Assets.Items.Single().Count);
        LocalRuneReconfigurationRules.ValidatePlan(account,assets,plan);
        var window=new LocalTalismanRerollCommand(182,65,target.Slot,target.Template.TemplateId);
        var all=LocalRuneReconfigurationRules.Plan(account,assets,window,catalog,plan.UsedAt,new(3,1,2));
        var rerolled=all.Character.Gameplay.SpecialAssets.Items.Single();
        Check.True(LocalSpecialAssetsRules.Same(target with
        {
            Rune=target.Rune with {First=3,Second=1,Third=2},
            Core153=target.Core153.SetItem(114,3).SetItem(115,1).SetItem(116,2)
        },rerolled));
        Check.Equal(1u,all.Assets.Items.Single().Count);
        LocalRuneReconfigurationRules.ValidatePlan(account,assets,all);
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.Plan(account,assets,window,catalog,plan.UsedAt,new(3,1,3)));
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.Plan(account,assets,request,catalog,plan.UsedAt,3));
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.Plan(account,assets,
            window with {ExpectedTemplate=target.Template.TemplateId+1},catalog,plan.UsedAt,all.Camps));
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.ValidatePlan(account,assets,all with {Camps=new(0,1,3)}));
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.ValidatePlan(account,assets,plan with {Assets=plan.Assets with {Gold=1}}));
        Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.ValidatePlan(account,assets,plan with {Camps=plan.Camps with {First=2}}));
        foreach(var bad in new[]{request with {Action=181},request with {List=46},request with {Reserved=1},request with {Argument0=80},
            request with {Argument1=0x20001},request with {Argument1=9}})
            Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.Plan(account,assets,bad,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),4));
        foreach(var badTarget in new[]{target with {Attributes=target.Attributes with {Locked=true}},
            target with {Template=target.Template with {Rune=target.Template.Rune! with {Job=1}}}})
        {
            var changedAccount=RuneEquipmentTests.Account(badTarget);
            var changedAssets=assets with {Owner=changedAccount.OwnerGuid,Epoch=changedAccount.Epoch,CharacterId=changedAccount.Selected!.Id,
                Revision=changedAccount.Selected.Revision};
            Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.Plan(changedAccount,changedAssets,request,catalog,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),4));
        }
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("rune-reconfiguration");
        var source=LocalRuneReconfigurationCatalog.ParseSource(10317421,Resource,Hash);
        var catalog=new Catalog(source);var character=f.Account.Selected!;
        byte grow=(byte)(character.Gameplay.Progression.GrowType&15);
        if(grow==0 && character.Job is not (9 or 10))
        {
            await f.Save(character with {Gameplay=character.Gameplay with
                {Progression=character.Gameplay.Progression with {GrowType=1}}});
            character=f.Account.Selected!;grow=1;
        }
        var template=new LocalSpecialTemplate(100400002,LocalSpecialItemKind.RuneTotem,34,0,1,(ushort)(1<<character.Job),Hash)
            {Rune=new(character.Job,grow,3,1,9)};
        var product=new LocalGiftSpecialProduct(template,ImmutableDictionary<byte,ushort>.Empty,0,0,0);
        var grant=LocalGiftSpecialRewards.Create(product,0,DateTimeOffset.UtcNow,123456,new(100400002,1,3,5));
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant]);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(source,3,DateTimeOffset.UtcNow));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},granted,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        ushort sourceSlot=f.Assets.Items.Single().Slot;ushort targetSlot=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Slot;
        var request=new LocalRuneReconfigurationCommand(507,sourceSlot,0,0,180,targetSlot,1);
        var plan=LocalRuneReconfigurationRules.Plan(f.Account,f.Assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),4);
        string before=await f.ReadFactsAsync();
        using(var discarded=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(before,await f.ReadFactsAsync());
        using(var write=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var committed=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal((byte)4,committed.Rune!.First);Check.Equal((byte)4,committed.Core153[114]);
        Check.Equal(2u,f.Assets.Items.Single().Count);
        await f.Reconnect(Guid.NewGuid());
        var restored=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(LocalSpecialAssetsRules.Same(committed,restored));Check.Equal(2u,f.Assets.Items.Single().Count);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var stale=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,plan,default);});
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalRuneReconfigurationExecutor(f.AssetsStore,catalog,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RuneReconfigurationBoot"));
        var route=new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Fallback());
        var routes=LocalRuneReconfigurationModule.Routes([route]).ToDictionary();
        var handler=routes[route.Key];
        byte[] body=new PacketWriter(19).U16(sourceSlot).U8(0).U32(0).U32(180).U32(targetSlot).U32(1).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,507,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,14),(0,14)}));
        Check.Bytes(LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(body)),frames[0].Body);
        Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)46,frames[2].Body[0]);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single().Rune!.First!=4);
        var window=routes[new(TransportKind.Game,PacketDirection.ClientToServer,1,1818)];
        async Task<RouteResult> SubmitWindow(uint expected)
        {
            frames.Clear();
            var requestBody=new PacketWriter(21).Raw(new byte[13]).U16(targetSlot).U32(expected).U16(sourceSlot).Bytes();
            var input=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1818,508,requestBody),
                TransportKind.Game,PacketDirection.ClientToServer);
            return await window.HandleAsync(input,context,default);
        }
        var priorFacts=await f.ReadFactsAsync();
        await SubmitWindow(template.TemplateId+1);
        Check.Bytes([0,0,0],frames.Single().Body);Check.Equal(priorFacts,await f.ReadFactsAsync());
        await SubmitWindow(template.TemplateId);
        Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(0,14),(1,1818)}));
        Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((byte)46,frames[1].Body[0]);Check.Bytes([1],frames[2].Body);
        var after=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(3,new[]{after.Rune!.First,after.Rune.Second,after.Rune.Third}.Distinct().Count());
        Check.Bytes(after.Core153.AsSpan(114,3).ToArray(),frames[1].Body.AsSpan(3+114,3).ToArray());
        Check.Equal(restored.InstanceId,after.InstanceId);Check.Equal(restored.Rune!.DetailId,after.Rune!.DetailId);
        var savedFacts=await f.ReadFactsAsync();
        await SubmitWindow(template.TemplateId);
        Check.Equal(savedFacts,await f.ReadFactsAsync());Check.Bytes([1],frames.Last().Body);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(0,f.Assets.Items.Length);
        Check.True(LocalSpecialAssetsRules.Same(after,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
    }
}
