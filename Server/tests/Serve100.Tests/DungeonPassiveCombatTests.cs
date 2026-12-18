using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Independently synthesized native reports and isolated MySQL schemas.
internal static partial class DungeonPassiveCombatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Passive native death74 and no-drop NOTI38 preserve independent exact wire vectors",NativeWire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Passive death requires one loaded frozen current-room template and native uncredited report",Qualification);
        yield return("Passive death SQLite prepare commit rollback replay reopen and old owner preserve one no-reward quest receipt",Transaction);
        yield return("Passive committed receipt rejects altered identity provenance body progress and rewards",StrictReceipt);
        yield return("Passive quest3205 empty terminal clears and enters settlement without boss confirmation",()=>TempleCenterSettlement(3205));
        yield return("Passive quest3210 terminal with a nonblocking actor enters settlement without boss confirmation",()=>TempleCenterSettlement(3210));
        yield return("Passive quest3627 wide object109000551 counts ordered first child3682 and confirms 0x40 once in town",Quest3627WidePassive);
        yield return("Passive quest5947 saves ten wide slaves109034854 across the full-eclipse map set",Quest5947WideSlaves);
        yield return("Passive quest5947 counts two wide slaves in the same room with distinct reports",Quest5947WideSlavesDuplicateRoom);
        yield return("Passive quest5964 saves fifteen wide sacrifices109022849 across the dark city map set",Quest5964WideSacrifices);
        foreach(ushort id in new ushort[]{3205,3210,3258})
        {
            ushort questId=id;
            yield return($"Passive quest{id} wide identity commits once with rollback and survives town completion without low-word alias",()=>StandaloneWide(questId));
            yield return($"Passive quest{id} real TCP confirms progress and claims once in the current dungeon without a truncated death notice",()=>StandaloneWideTcp(questId));
        }
    }
    private const uint Code=13099;
    private static LocalQuestDefinition Basis=>LocalQuestCatalog.Parse(3146,LocalGameplayRulesTests.MeetNpc);
    private static LocalQuestDefinition Parent=>Basis with {Kind=LocalQuestKind.QuestClear,Subtype=2,
        Data=[3157,3054],Children=[3157,3054],Hash=new('B',64),DestinationDungeons=[3]};
    private static LocalQuestDefinition Passive=>Basis with {Id=3157,Kind=LocalQuestKind.HuntEnemy,Subtype=-1,
        Data=[3,-1,13099,3,1],Parent=3146,Hash=new('C',64),Children=[],DestinationDungeons=[3]};
    private static LocalQuestDefinition Terminal=>Basis with {Id=3054,Kind=LocalQuestKind.ClearMap,Data=[76136],
        Parent=3146,Hash=new('D',64),Children=[],DestinationDungeons=[3]};
    private sealed class Catalog(ImmutableArray<LocalQuestDefinition> definitions=default) : ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All=>definitions.IsDefault?[Parent,Passive,Terminal]:definitions;
        public LocalQuestDefinition? Get(ushort id)=>All.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    // These providers must never be queried for a passive object's zero-reward death.
    private sealed class NoExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>throw new InvalidOperationException("Passive death requested monster EXP provenance");
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)
            =>throw new InvalidOperationException("Passive death requested monster EXP");
    }
    private static byte[] Body(uint code=Code,ushort owner=ushort.MaxValue,byte count=0)
    {
        byte[] body=new byte[74+14*count];
        BinaryPrimitives.WriteUInt32LittleEndian(body,code);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=count;
        // Native tail/trailer are opaque. They are deliberately nonzero so a
        // fixture cannot accidentally conceal truncation or partial replay checks.
        for(int i=31+14*count;i<body.Length;i++)body[i]=(byte)(i*7+3);
        return body;
    }
    private static LocalDungeonDeathCommand Report(byte[]? body=null)
    {
        body??=Body();return new(BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)),body.ToImmutableArray());
    }
    private static Task NativeWire()
    {
        var body=Body();Check.Equal(74,body.Length);
        Check.Bytes(Convert.FromHexString("2B330000FFFF"),body[..6]);Check.Equal((byte)0,body[30]);
        var decoded=LocalDungeonPackets.ReadDeathReport(body);
        Check.Equal(Code,decoded.ActorKey);Check.Equal(ushort.MaxValue,decoded.ReportedOwnerKey);
        Check.Equal(0UL,decoded.Field6);Check.Equal(0U,decoded.Field14);
        Check.Equal(0UL,decoded.Field18);Check.Equal(0U,decoded.Field26);Check.True(decoded.Entries.IsEmpty);
        Check.Bytes(body[31..70],decoded.NativeTail.ToArray());Check.Bytes(body[70..],decoded.OpaqueTrailer.ToArray());
        Check.Bytes(body,decoded.CompleteBody.ToArray());
        Check.Bytes(Convert.FromHexString("2B3300000000FF00"),LocalDungeonPackets.DeathNotice((ushort)Code));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadDeathReport(body[..73]));
        var mismatched=(byte[])body.Clone();mismatched[30]=1;
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadDeathReport(mismatched));
        return Task.CompletedTask;
    }
    private static LocalDungeonCombatOutcome Outcome(CommandEffect effect)=>(LocalDungeonCombatOutcome)effect.Outcome!;
    private static void Rejected(CommandEffect effect)
    {
        Check.True(effect.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,Outcome(effect).Result);
        Check.True(!Outcome(effect).Apply);Check.True(Outcome(effect).StateChanges.IsEmpty);
    }
    private static void Ignored(Fixture f,CommandEffect effect,bool actorZero=false,
        LocalAccountSnapshot? account=null,LocalDungeonState? run=null)
    {
        var ignored=Outcome(effect);
        Check.True(effect.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Accepted,ignored.Result);
        Check.True(!ignored.Apply&&ignored.StateChanges.IsEmpty&&ignored.Actor==0);
        Check.True(ReferenceEquals(account??f.Account,ignored.Account)&&ReferenceEquals(f.Assets,ignored.Assets)
            &&ReferenceEquals(run??f.Run,ignored.Run));
        Check.True(!ignored.QuestChanged&&ignored.ExperienceAward==0&&ignored.Drops.IsEmpty);
        if(actorZero)Check.True(ignored.Reason is null);
        else Check.True(ignored.Reason?.StartsWith("scripted/no-living op39 accepted as no-op",StringComparison.Ordinal)==true);
    }
    private static async Task Qualification()
    {
        await using var f=await Fixture.Create();long revision=f.Account.Selected!.Revision;
        var selected=f.Account.Selected!;
        foreach(var report in new[]
        {
            Report(Body(owner:selected.Id)),Report(Body(owner:0)),Report(Body(count:1)),
            Report() with {ActorKey=Code+1},Report() with {ReportedOwnerKey=0},
            Report() with {CompleteBody=[]},Report() with {CompleteBody=Body()[..73].ToImmutableArray()},
            Report() with {CompleteBody=Body().Concat(new byte[]{0}).ToImmutableArray()}
        })Rejected(await f.Execute(report));
        foreach(int fieldOffset in new[]{6,14,18,26})
        {var body=Body();body[fieldOffset]=1;Rejected(await f.Execute(Report(body)));}
        var room=f.Run.Room!;var definition=f.Run.Definition!;
        foreach(var run in new[]
        {
            f.Run with {Phase=LocalDungeonPhase.Loading},f.Run with {RunId=Guid.Empty},
            f.Run with {Owner=Guid.NewGuid()},f.Run with {Epoch=f.Run.Epoch+1}
        })Ignored(f,await f.Executor().ExecuteAsync(Report(),f.Context(run:run),default),run:run);
        foreach(var run in new[]
        {
            f.Run with {DungeonCleared=true},
            f.Run with {DeadPassiveObjects=ImmutableHashSet.Create(((byte)0,(byte)0,Code))},
            f.Run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
            f.Run with {Room=room with {PassiveObjectCodes=[]}},
            f.Run with {Room=room with {PassiveObjectCodes=[Code,Code]}},
            f.Run with {ActorFirst=(ushort)Code},
            f.Run with {Definition=definition with {ResourceHash=""}},
            f.Run with {Definition=definition with {QuestConnections=ImmutableHashSet<ushort>.Empty}},
            f.Run with {Definition=definition with {MazeIndex=0,Start=room with {PassiveObjectCodes=[]},Rooms=[room with {PassiveObjectCodes=[]}]},
                Room=room with {PassiveObjectCodes=[]}}
        })Rejected(await f.Executor().ExecuteAsync(Report(),f.Context(run:run),default));
        foreach(var invalid in new[]
        {
            new Catalog([Parent with {Subtype=1},Passive,Terminal]),
            new Catalog([Parent with {Children=[3054]},Passive,Terminal]),
            new Catalog([Parent,Passive with {Parent=0},Terminal]),
            new Catalog([Parent,Passive with {DestinationDungeons=[4]},Terminal]),
            new Catalog([Parent,Passive with {Data=[4,-1,13099,3,1]},Terminal]),
            new Catalog([Parent,Passive with {Data=[3,-1,13098,3,1]},Terminal]),
            new Catalog([Parent,Passive with {Data=[3,-1,13099,1,1]},Terminal])
        })Rejected(await f.Executor(quests:invalid).ExecuteAsync(Report(),f.Context(),default));
        Rejected(await f.Executor(enabled:false).ExecuteAsync(Report(),f.Context(),default));
        var dead=selected with {Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {Hp=0}}};
        var deadAccount=f.Account with {Selected=dead};
        Ignored(f,await f.Executor().ExecuteAsync(Report(),f.Context(account:deadAccount),default),account:deadAccount);
        var orphan=selected with {Gameplay=selected.Gameplay with {Quests=selected.Gameplay.Quests with
            {Active=selected.Gameplay.Quests.Active.Remove(3146)}}};
        Rejected(await f.Executor().ExecuteAsync(Report(),f.Context(account:f.Account with {Selected=orphan}),default));
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(1U,durable.Selected.Gameplay.Quests.Active[3157].Remaining[0]);
        var unchangedAssets=await f.Store.ReadAssetsAsync(durable,default);
        Check.True(unchangedAssets.Receipts.IsEmpty);Check.True(LocalItemRules.SameAssets(f.Assets,unchangedAssets));
        Check.True(f.Run.DeadPassiveObjects.IsEmpty);Check.True(f.Run.DeadActors.IsEmpty);
    }
    private static async Task Sql(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync();
    }
    private static async Task Transaction()
    {
        await using var f=await Fixture.Create();long originalRevision=f.Account.Selected!.Revision;
        await Sql(f.Database,"""
            CREATE TRIGGER passive_prepare_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic passive receipt failure';
            END IF; END
            """);
        Rejected(await f.Execute(Report()));await f.AssertUnchanged(originalRevision);
        await Sql(f.Database,"DROP TRIGGER passive_prepare_failure");
        var abandoned=await f.Execute(Report());Check.True(abandoned.Prepared is not null);
        abandoned.Prepared!.Dispose();await f.AssertUnchanged(originalRevision);
        var rollback=await f.Executor(new RollbackStore(f.Store)).ExecuteAsync(Report(),f.Context(),default);
        Check.True(rollback.Prepared is not null);
        using(rollback.Prepared!)
        {
            Check.Equal(LocalDungeonCombatStatus.Accepted,Outcome(rollback.Prepared!.Success).Result);
            var failure=rollback.Prepared.Commit();Check.True(failure is not null);Rejected(failure!);
        }
        await f.AssertUnchanged(originalRevision);
        var effect=await f.Execute(Report());Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var next=Outcome(effect.Prepared!.Success);
            Check.True(f.Run.DeadPassiveObjects.IsEmpty);Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[3157].Remaining[0]);
            Check.Equal(LocalDungeonCombatStatus.Accepted,next.Result);Check.Equal((ushort)Code,next.Actor);
            Check.Equal(LocalDungeonCombatRules.PassiveVersion,next.ProvenanceVersion);
            Check.Equal(0U,next.ExperienceAward);Check.True(next.Drops.IsEmpty);Check.True(next.QuestChanged);
            Check.True(!next.LeveledUp);Check.True(next.Run.DeadPassiveObjects.SetEquals(new[]{((byte)0,(byte)0,Code)}));
            Check.True(next.Run.DeadActors.IsEmpty);Check.True(next.Run.ClearedRooms.IsEmpty);Check.True(!next.Run.DungeonCleared);
            Check.True(next.Run.MonsterExperienceTotals.All(value=>value==0));Check.True(next.Run.GroundDrops.IsEmpty);
            Check.Equal("",next.DropRuleHash);Check.True(LocalAssetsRules.SameWeapons(f.Assets,next.Assets!));
            Check.True(next.Assets!.Items.SequenceEqual(f.Assets.Items));Check.Equal(f.Assets.Gold,next.Assets.Gold);
            Check.Equal(f.Assets.Coin,next.Assets.Coin);Check.Equal(f.Assets.Cera,next.Assets.Cera);
            Check.True(effect.Prepared.Commit() is null);f.Adopt(next);
        }
        string key=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,Code);var receipt=f.Assets.Receipts[key];
        Check.Equal(originalRevision+1,f.Account.Selected.Revision);Check.Equal(f.Account.Selected.Revision,receipt.Revision);
        Check.Equal(1,f.Assets.Receipts.Count);Check.True(receipt.Grants.IsEmpty);
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[3157].Remaining[0]);
        Check.True(f.Account.Selected.Gameplay.Quests.Active[3157].Receipts.Contains(key));
        Check.Equal(0U,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(100U,f.Account.Selected.Gameplay.Progression.Hp);
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(3157));
        Check.Equal(2U,LocalQuestsRules.Remaining(f.Account.Selected,f.Assets,Parent,f.Catalog));
        var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input)!;
        Check.Bytes(Body(),Convert.FromBase64String(input.Body));
        Check.True(JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result) is not null);
        var committed=LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets,f.Run,f.Run.Room!,Code);
        Check.True(committed is not null);Check.Equal(LocalDungeonCombatRules.PassiveVersion,committed!.ProvenanceVersion);
        long revision=f.Account.Selected.Revision;
        var replay=await f.Execute(Report());Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Replay,Outcome(replay).Result);Check.Equal(0U,Outcome(replay).ExperienceAward);
        var altered=Body();altered[^1]^=1;Rejected(await f.Execute(Report(altered)));
        var reopened=await f.ColdStoreAsync();
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3157].Remaining[0]);
        Check.Equal(receipt.Input,assets.Receipts[key].Input);Check.Equal(receipt.Result,assets.Receipts[key].Result);
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(durable,assets,f.Run,f.Run.Room!,Code) is not null);
        await reopened.ReleaseOwnerAsync(durable.OwnerGuid,default);
        using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Check.True(login.Proposed.Epoch>durable.Epoch);}
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>reopened.ReadAssetsAsync(durable,default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Executor(reopened).ExecuteAsync(Report(),f.Context(),default));
    }
    private static async Task StrictReceipt()
    {
        await using var f=await Fixture.Create();var effect=await f.Execute(Report());
        using(effect.Prepared!)
        {var next=Outcome(effect.Prepared!.Success);Check.True(effect.Prepared.Commit() is null);f.Adopt(next);}
        var room=f.Run.Room!;string key=LocalDungeonCombatRules.PassiveKey(f.Run,room,Code);
        var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input)!;
        var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result)!;
        Check.Equal(LocalDungeonCombatRules.Source,input.Source);Check.Equal(LocalDungeonCombatRules.PassiveVersion,input.Version);
        Check.Equal((ushort)Code,result.Actor);Check.Equal(0U,result.ExperienceAward);Check.True(result.QuestChanged);
        Check.True(LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,f.Assets with
            {Receipts=f.Assets.Receipts.Remove(key)},f.Run,room,Code) is null);
        void Invalid(LocalRewardReceipt changed,LocalDungeonState? run=null,LocalDungeonRoom? target=null,
            LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
        {
            run??=f.Run;target??=room;assets??=f.Assets;
            string changedKey=LocalDungeonCombatRules.PassiveKey(run,target,Code);
            var changedAssets=assets with {Receipts=assets.Receipts.Remove(key).SetItem(changedKey,changed)};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedPassiveDeath(account??f.Account,
                changedAssets,run,target,Code));
        }
        foreach(var changed in new[]
        {
            receipt with {Key=key+":wrong"},receipt with {Revision=0},receipt with {Revision=f.Assets.Revision+1},
            receipt with {Input="null"},receipt with {Input="{"},receipt with {Result="null"},receipt with {Result="{"},
            receipt with {Grants=[new(Guid.NewGuid(),123,0,65,1)]},receipt with {Grants=default}
        })Invalid(changed);
        foreach(var changed in new[]
        {
            input with {Source="Untrusted"},input with {Version=LocalDungeonCombatRules.Version},
            input with {Account="other"},input with {OwnerGuid=Guid.NewGuid()},input with {Epoch=input.Epoch+1},
            input with {Character=2},input with {RunId=Guid.NewGuid()},input with {Dungeon=4},input with {MazeIndex=0},
            input with {RoomX=1},input with {RoomY=1},input with {MapId=76136},input with {PassiveOrdinal=1},
            input with {Code=Code+1},input with {ResourceHash=new('F',64)},input with {Class=0},input with {Opcode=33},
            input with {Body=null!},input with {Body="!invalid base64!"},input with {Body=Convert.ToBase64String(Body()[..73])},
            input with {Body=Convert.ToBase64String(Body(owner:f.Account.Selected!.Id))},
            input with {Body=Convert.ToBase64String(Body(count:1))},input with {Body=Convert.ToBase64String(Body(Code+1))}
        })Invalid(receipt with {Input=JsonSerializer.Serialize(changed)});
        foreach(var changed in new[] {result with {Actor=402},result with {ExperienceAward=1},result with {QuestChanged=false}})
            Invalid(receipt with {Result=JsonSerializer.Serialize(changed)});
        // Canonical complete input is intentional: even added fields cannot be
        // silently ignored and then reused as a permanent committed identity.
        var expanded=JsonNode.Parse(receipt.Input)!;expanded["AdditionalClientIdentity"]=1;
        Invalid(receipt with {Input=expanded.ToJsonString()});
        Invalid(receipt,run:f.Run with {DeadPassiveObjects=ImmutableHashSet<(byte,byte,uint)>.Empty});
        Invalid(receipt,run:f.Run with {ActorFirst=(ushort)Code});
        Invalid(receipt,run:f.Run with {Owner=Guid.NewGuid()});
        Invalid(receipt,assets:f.Assets with {Revision=f.Assets.Revision+1});
        Invalid(receipt,target:room with {PassiveObjectCodes=[Code,Code]});
        var nextRun=f.Run with {RunId=Guid.NewGuid()};
        Invalid(receipt with {Key=LocalDungeonCombatRules.PassiveKey(nextRun,room,Code)},run:nextRun);
        var otherMaze=f.Run with {Definition=f.Run.Definition! with {MazeIndex=1}};
        Invalid(receipt with {Key=LocalDungeonCombatRules.PassiveKey(otherMaze,room,Code)},run:otherMaze);
        var otherRoom=room with {X=1};
        var moved=f.Run with {Room=otherRoom,Definition=f.Run.Definition! with {Start=otherRoom,Rooms=[otherRoom]},
            DeadPassiveObjects=ImmutableHashSet.Create(((byte)1,(byte)0,Code))};
        Invalid(receipt with {Key=LocalDungeonCombatRules.PassiveKey(moved,otherRoom,Code)},run:moved,target:otherRoom);
        Check.Equal(receipt.Input,(await f.Store.ReadAssetsAsync(f.Account,default)).Receipts[key].Input);
    }
    private sealed class RollbackStore(MySqlStateStore actual) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new Write(await actual.PrepareGameplayChangeAsync(expected,before,character,next,token));
        private sealed class Write(IPreparedLocalAssetsWrite actual) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){actual.Dispose();throw new LocalEntryPersistenceException("SyntheticPassiveRollback",new IOException("Injected after proved MySQL rollback"));}
            public void Dispose()=>actual.Dispose();
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlTestDatabase Database {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public required MySqlStateStore Store {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        public required LocalDungeonState Run {get;set;}
        public Catalog Catalog {get;init;}=new();
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalDungeonState? run=null,LocalAssetsSnapshot? assets=null)
            =>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account??Account).Add(typeof(LocalAssetsSnapshot),assets??Assets)
                .Add(typeof(LocalDungeonState),run??Run).Add(typeof(LocalDungeonSettlementState),Settlement)));
        public LocalDungeonSettlementState Settlement=LocalDungeonSettlementState.Empty;
        public LocalDungeonCombatExecutor Executor(ILocalAssetsStore? store=null,bool enabled=true,ILocalQuestCatalog? quests=null)
            =>new(store??Store,quests??Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),enabled);
        public ValueTask<CommandEffect> Execute(LocalDungeonDeathCommand report)=>Executor().ExecuteAsync(report,Context(),default);
        public void Adopt(LocalDungeonCombatOutcome outcome){Account=outcome.Account;Assets=outcome.Assets!;Run=outcome.Run;}
        public async Task AssertUnchanged(long revision)
        {
            var saved=await Store.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,default);
            Check.Equal(revision,saved.Selected!.Revision);Check.Equal(1U,saved.Selected.Gameplay.Quests.Active[3157].Remaining[0]);
            Check.Equal(0U,saved.Selected.Gameplay.Progression.Experience);Check.Equal(100U,saved.Selected.Gameplay.Progression.Hp);
            Check.True((await Store.ReadAssetsAsync(saved,default)).Receipts.IsEmpty);
            Check.True(Run.DeadPassiveObjects.IsEmpty);Check.True(Run.DeadActors.IsEmpty);Check.True(Run.ClearedRooms.IsEmpty);
        }
        public static async Task<Fixture> CreateOwned(Func<MySqlTestDatabase,MySqlWriteLease,Task<Fixture>> seed)
        {
            var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                return await seed(database,lease);
            }
            catch
            {
                try{if(lease is not null)await lease.DisposeAsync();}
                finally{await database.DisposeAsync();}
                throw;
            }
        }
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await Database.Factory.ClearPoolAsync();
            return new MySqlStateStore(Lease);
        }
        public async ValueTask DisposeAsync()
        {
            try{await Lease.DisposeAsync();}
            finally{await Database.DisposeAsync();}
        }
        public static Task<Fixture> Create(bool standalone=false,Guid? owner=null,ushort standaloneId=3205)
            =>CreateOwned(async (database,lease)=>
        {
            var store=new MySqlStateStore(lease);LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,"PASSIVE",template,1,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
            var quest=StandaloneQuest(standaloneId);
            var assets=await store.ReadAssetsAsync(account,default);var catalog=standalone?new Catalog([quest]):new Catalog();
            var accepted=LocalQuestsRules.Accept(account.Selected!,assets,standalone?quest:Parent,catalog);
            if(!standalone)accepted=LocalQuestsRules.Accept(accepted,assets,Passive,catalog);
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,accepted,assets,default))
            {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
            var room=new LocalDungeonRoom(0,0,standalone?(standaloneId switch {3210=>53508U,3258=>70092U,_=>53493U}):76131U,[new(1,5,0)]){PassiveObjectCodes=[standalone?(uint)quest.Data[2]:Code]};
            var definition=new LocalDungeonDefinition(standalone?(uint)quest.Data[0]:3U,1,2,0,0,room)
                {Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create(standalone?standaloneId:(ushort)3146)};
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[definition.Id],definition)
                {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var result=new Fixture(){Database=database,Lease=lease,Store=store,Account=account,Assets=assets,Run=run,Catalog=catalog};
            if(standalone&&standaloneId==3258)
            {
                result.Run=run with {DungeonCleared=true};
                result.Settlement=new(run.Owner,run.Epoch,run.CharacterId,run.RunId,500,ResultSent:true);
            }
            return result;
        });
    }
}
