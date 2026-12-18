using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WatcherGaugeTests
{
    private const uint Box=490022949;
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Text="""
        [name]
        `Synthetic gauge box`
        [grade]
        1
        [rarity]
        2
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[trade]`
        [price]
        0
        [cool time]
        1000
        [icon]
        `Item/stackable/material_cn.img` 217
        [stackable type]
        `[waste]` 0
        [move wav]
        `PAPER_TOUCH`
        [action type]
        `[add watcher gauge]` 30000
        [/action type]
        [stack limit]
        1000
        [impossible contents]
        `ban redeemitem`
        [/impossible contents]
        [action usable place]
        `[village]`
        [/action usable place]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Prion town potion exact resource prepares five-entry effect with shared cooldown and expiry",PrionResource);
        yield return("Prion town potion preserves five entries daily reset source level and existing effect refusals",PrionPlanning);
        yield return("Prion town potion SQL rollback replay and reconnect preserve one debit cooldown and five entries",PrionPersistence);
        yield return("Prion C44 callback precedes committed inventory without an announcement and replay never reapplies",PrionHost);
        yield return("Watcher gauge box exact resource rejects changed effects permissions lifetime and other IDs",Resources);
        yield return("Watcher gauge old JSON defaults zero and town box planning enforces source cooldown and capacity",Rules);
        yield return("Watcher gauge SQLite box debit and saved gauge roll back together and replay reconnect do not repeat",Storage);
        yield return("Watcher gauge Host committed C44 ACK and bag precede N2086 and replay never adds a notice",Host);
        yield return("Watcher native507 routes action294 with independent complete ACK bytes and preserves other actions",Native507Wire);
        yield return("Watcher native507 preserves real zero reference exact gauge source prerequisite and C44 compatibility",Native507Rules);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Watcher actual490022949 PVF source prepares ordinary acquisition and exact30000 town effect",ActualResources);
        yield return("Prion actual three potion resources prepare acquisition complete expiry and five-entry effect",ActualPrionResources);
        yield return("Wisdom buff potion 490708540 prepares its complete town-only effect",ActualWisdomBuffResource);
        yield return("Wisdom crafted tracking potion 10320043 preserves thirty minutes, five entry charges and rollback",CraftedWisdomTracker);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Prion town potion MySQL rollback replay and cold reconnect preserve one source debit and five entries",()=>PrionPersistence(true));
        yield return("Watcher gauge MySQL box debit gauge rollback replay and cold reconnect are atomic",MySqlStorage);
        yield return("Watcher native507 real TCP MySQL rollback replay cooldown prerequisite cap send failure and cold restore",Native507MySqlTcp);
    }
    private static LocalItemTemplate Template(uint id=Box,string text=Text)=>LocalPvfItemTemplates.Parse(id,false,text,Hash);
    private static LocalPotionDefinition Definition()=>LocalPvfPotionCatalog.Parse(Template(),Text);
    private static Task Resources()
    {
        var template=Template();var parsed=Definition();
        Check.Equal(30000,parsed.WatcherGaugeAward);Check.Equal(1000u,parsed.CooldownMilliseconds);
        Check.True(parsed.CooldownGroup is null&&parsed.Hp is null&&parsed.Mp is null&&parsed.Dungeons.IsEmpty);
        Check.True(LocalItemRules.SameBoxSourceTemplate(template,parsed.AcquisitionTemplate!));
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text));Check.Equal(parsed,catalog.GetPotion(Box)!);
        foreach(string bad in new[]{Text.Replace("30000","30001"),Text.Replace("`[village]`","`[dungeon]`"),
            Text.Replace("1000\n[icon]","999\n[icon]"),Text.Replace("[stack limit]\n1000","[stack limit]\n999"),
            Text.Replace("[/action type]",""),Text.Replace("[/action usable place]",""),Text.Replace("[/impossible contents]",""),
            Text+"\n[action type]\n`[add watcher gauge]` 30000\n[/action type]\n",
            Text+"\n[hp recovery]\n`+` 1 0 `myself`\n",Text+"\n[expiration date]\n`2030-01-01 06:00:00`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(490022948),Text));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template with {StackLimit=999},Text));
        Check.True(!catalog.Prepare(template,Text.Replace("30000","1")));Check.Equal(parsed,catalog.GetPotion(Box)!);
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        var old=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(LocalGameplayProfile.Empty))!;
        Check.Equal(0,LocalWatcherGaugeRules.Read(old));Check.True(!JsonSerializer.Serialize(old).Contains("WatcherGauge",StringComparison.Ordinal));
        Check.Equal(30000,JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(old with {WatcherGauge=30000}))!.WatcherGauge);
        Check.Throws<InvalidDataException>(()=>LocalWatcherGaugeRules.Read(old with {WatcherGauge=-1}));
        Check.Throws<InvalidDataException>(()=>LocalWatcherGaugeRules.Read(old with {WatcherGauge=300001}));
        await using var f=await Create();var c=f.Account.Selected!;var source=Source(f);var request=Request(source);var definition=Definition();
        var plan=LocalPotionRules.Plan(f.Account,f.Assets,request,definition,1_000_000);
        Check.Equal(30000,plan.Character.Gameplay.WatcherGauge);Check.Equal(source.Count-1,Source(plan.Assets).Count);
        Check.Equal(c.Gameplay.Progression,plan.Character.Gameplay.Progression);Check.Equal(c.Stats,plan.Character.Stats);
        var capped=LocalPotionRules.Plan(f.Account with {Selected=c with {Gameplay=c.Gameplay with {WatcherGauge=290000}}},f.Assets,request,definition,1_000_000);
        Check.Equal(300000,capped.Character.Gameplay.WatcherGauge);
        foreach(var invalid in new[]{definition with {WatcherGaugeAward=0},definition with {WatcherGaugeAward=1},
            definition with {TemplateId=490022948},definition with {Hp=new(false,1,0)},definition with {CooldownMilliseconds=0},
            definition with {CooldownGroup=0},definition with {AcquisitionTemplate=null}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,invalid,1_000_000));
        foreach(var invalid in new[]{source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=1000}},source with {Template=source.Template with {ResourceExpiration=1000}},
            source with {Template=source.Template with {ResourceHash=new string('B',64)}},source with {Template=source.Template with {StackLimit=999}},
            source with {Location=2},source with {Slot=120}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,Replace(f.Assets,invalid),request,definition,1_000_000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets,request,definition,1_000_000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=c with {Gameplay=c.Gameplay with {WatcherGauge=300000}}},f.Assets,request,definition,1_000_000));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account with {Selected=plan.Character},plan.Assets,request,definition,1_000_999));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,definition,1_000_000,
            new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,c.Id,LocalDungeonPhase.Selecting,0,[],null,0)));
    }
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,LocalItemAsset replacement)
        =>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(i=>i.InstanceId==replacement.InstanceId?replacement:i));
    private static LocalItemAsset Source(QuestCinematicTests.Fixture f)=>Source(f.Assets);
    private static LocalItemAsset Source(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==Box);
    private static LocalPotionUseCommand Request(LocalItemAsset source,ushort sequence=321)=>new(sequence,source.Slot,0,0x01020304,Box);
    private static async Task<QuestCinematicTests.Fixture> Create(Guid? owner=null,bool mysql=false)
    {
        var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner):await QuestCinematicTests.Fixture.Create("watcher-gauge",owner);
        try
        {
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(Template(),3,new(0,0))]);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static Task Storage()=>Persistence(false);
    private static Task MySqlStorage()=>Persistence(true);
    private static async Task Persistence(bool mysql)
    {
        await using var f=await Create(mysql:mysql);var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(Template(),Text));
        var request=Request(Source(f));var executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>1_000_000);
        string ready=await f.ReadFactsAsync();
        async Task Sql(string sql)
        {
            if(mysql){await f.ExecuteMySqlAsync(sql);return;}
            await using var db=new SqliteConnection("Data Source="+f.File);await db.OpenAsync();using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        await Sql(mysql?"CREATE TRIGGER fail_watcher_gauge BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='watcher rollback'"
            :"CREATE TRIGGER fail_watcher_gauge BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'watcher rollback'); END");
        try
        {
            var failure=await executor.ExecuteAsync(request,f.Context(),default);using var write=failure.Prepared;
            var failed=(LocalPotionOutcome)(write is null?failure:write.Commit()??write.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,failed.Result);Check.True(!failed.WatcherGaugeChanged);Check.Equal(ready,await f.ReadFactsAsync());
            Check.Equal(0,f.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(3u,Source(f).Count);
        }
        finally{await Sql("DROP TRIGGER fail_watcher_gauge");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        using(var write=effect.Prepared!)
        {
            Check.Equal(ready,await f.ReadFactsAsync());
            var used=(LocalPotionOutcome)(write.Commit()??write.Success).Outcome!;
            Check.Equal(LocalPotionStatus.Used,used.Result);Check.True(used.WatcherGaugeChanged);f.Account=used.Account;f.Assets=used.Assets!;
            var context=f.Context() with {Snapshot=f.Context().Snapshot with {Modules=f.Context().Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
            var replay=(LocalPotionOutcome)(await executor.ExecuteAsync(request,context,default)).Outcome!;
            Check.Equal(LocalPotionStatus.Replay,replay.Result);Check.True(!replay.WatcherGaugeChanged);
        }
        Check.Equal(30000,f.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(2u,Source(f).Count);string committed=await f.ReadFactsAsync();
        await f.Reconnect(Guid.NewGuid());Check.Equal(30000,f.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(2u,Source(f).Count);
        var retry=(LocalPotionOutcome)(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!;
        Check.Equal(LocalPotionStatus.Rejected,retry.Result);Check.True(!retry.WatcherGaugeChanged);Check.Equal(committed,await f.ReadFactsAsync());
        if(mysql)
        {
            var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.Equal(30000,saved.Selected!.Gameplay.WatcherGauge);Check.Equal(2u,Source(await cold.ReadAssetsAsync(saved,default)).Count);
        }
    }
    private sealed record BootOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticGaugeBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Boot:ICommandExecutor
    {
        public QuestCinematicTests.Fixture F=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("GaugeBoot",new BootOutcome(F.Account,F.Assets))):Executor.ExecuteAsync(command,context,token);
    }
    private static async Task Host()
    {
        var boot=new Boot();await using var owner=new GameSession(8,boot);await using var f=await Create(owner.Id);boot.F=f;
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(Template(),Text));boot.Executor=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>1_000_000);
        await owner.SubmitAsync(new ObserveFrameCommand("GaugeBoot"));var request=Request(Source(f));var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=new PacketWriter().U16(request.Slot).U8(0).U32(request.NativeReference).U32(Box).U32(0).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,44,request.Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
        var handler=LocalPotionModule.Routes().Single().Value;await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{44,14,2086}));Check.Equal((byte)1,frames[0].Body[0]);
        Check.Bytes(Convert.FromHexString("30750000"),frames[2].Body);Check.Equal(30000,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.WatcherGauge);
        frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{44,14}));Check.Equal((byte)0,frames[0].Body[0]);
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);
    }
    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);items.Prepare([Box]);var source=items.Get(Box)!;
        Check.True(source is not null);var effect=items.GetPotion(Box);Check.True(effect is not null);
        Check.Equal(30000,effect!.WatcherGaugeAward);Check.Equal(1000u,effect.CooldownMilliseconds);Check.Equal(1000u,source!.StackLimit);
        Check.True(LocalItemRules.SameBoxSourceTemplate(source,effect.AcquisitionTemplate!));return Task.CompletedTask;
    }
}
