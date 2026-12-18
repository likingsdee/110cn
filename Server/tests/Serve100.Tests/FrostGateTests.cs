using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FrostGateTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Frost quest3148 cinematic controller SQLite rollback exact replay and source fences open only the plot gate",Transaction);
        yield return("Frost quest3148 real TCP cinematic39 opens native45 boss entry without awarding or finishing the quest",()=>Tcp(false));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Frost quest3148 actual PVF frozen movie and action allow real TCP controller39 then boss45",()=>Tcp(true));}
    private sealed class NoExperience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>throw new InvalidOperationException("Plot controller cannot award EXP");}
    private sealed class NoDrops : ILocalDungeonDropCatalog
    {public string Hash=>new('D',64);public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>throw new InvalidOperationException("Plot controller cannot roll drops");}
    private sealed class Towns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>false;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Catalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {public ImmutableArray<uint> Available(int gate,byte level)=>[9];public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>definition;}
    private sealed class Fixture
    {
        public required SqliteStateStore Store;public required string Path;public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;public required LocalDungeonState Run;public required ILocalQuestCatalog Quests;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),Run)));
        public LocalDungeonCombatExecutor Combat()=>new(Store,Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new FoundationExecutor(),true,new NoDrops());
        public ICommandExecutor Executor()=>new LocalDungeonExecutor(Store,new Towns(),new Catalog(Run.Definition!),
            new LocalEntryExecutor(Store,new CommerceIntegrationTests.Characters()),Store,Quests,true);
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot value:Account=value;break;case LocalAssetsSnapshot value:Assets=value;break;case LocalDungeonState value:Run=value;break;}
            return actual;
        }
        public LocalDungeonDeathCommand Report()
        {
            ushort actor=LocalDungeonNavigation.ActorBase(Run);byte[] body=new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);body[68]=7;body[^1]=0xA5;
            return new(actor,ushort.MaxValue,body.ToImmutableArray());
        }
    }
    private static async Task<Fixture> New(Guid? owner=null,bool actual=false)
    {
        LocalQuestDefinition quest;LocalDungeonDefinition definition;LocalQuestDefinition? prerequisite=null;
        if(actual)
        {
            using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
            var quests=new LocalQuestCatalog(resources);quests.Prepare([3147,3148]);quest=quests.Get(3148)!;prerequisite=quests.Get(3147)!;
            definition=new LocalDungeonCatalog(resources).PreparedDefinitions().Single(d=>d.Id==9&&d.MazeIndex==1);
            string mapPath=resources.ReadIndex("map",1048576).Entries[76155],map=resources.ReadText(mapPath,1048576);
            string action=resources.ReadText(mapPath[..(mapPath.LastIndexOf('/')+1)]+"Action/Map_76155.act",1048576);
            string movie=resources.ReadText(resources.ReadIndex("cinematic",1048576).Entries[7],1048576);
            string monster=resources.ReadText(resources.ReadIndex("monster",1048576).Entries[107000909],1048576);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.FreezeFrostGate(definition,map,action.Replace("3 1 130","2 1 130",StringComparison.Ordinal),movie,monster));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.FreezeFrostGate(definition,map,action,movie.Replace("[DESTROY]","[UNKNOWN]",StringComparison.Ordinal),monster));
            var frozen=LocalDungeonCatalog.FreezeFrostGate(definition,map,action,movie,monster);
            Check.True(frozen.ResourceHash!=LocalDungeonCatalog.FreezeFrostGate(definition,map,action,movie,monster+"\n").ResourceHash);
        }
        else
        {
            quest=LocalQuestCatalog.Parse(3148,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
                .Replace("100\n[/int data]","76156\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n9 -1\n[/dungeon info]\n") with {MinimumLevel=8};
            var plot=new LocalDungeonRoom(2,1,76155,[new(107000909,11,3){Dummy=true}]);
            var boss=new LocalDungeonRoom(3,1,76156,[new(99,11,3)]);
            definition=new(9,8,1,3,1,plot){Rooms=[plot,boss],QuestConnections=ImmutableHashSet.Create((ushort)3148),ResourceHash=new('F',64)};
        }
        var catalog=prerequisite is null?new LocalGameplayRulesTests.QuestCatalog(quest):new LocalGameplayRulesTests.QuestCatalog(prerequisite,quest);
        string path=System.IO.Path.Combine(Program.Work,"frost-gate-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),
            new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,ImmutableDictionary<ushort,byte>.Empty.Add(3147,1)),true);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=profile};
        using(var create=await store.PrepareCreateAsync(account,"FROSTGATE",template,1,default)){create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);var character=account.Selected! with {Level=9};
        character=LocalQuestsRules.Accept(character,assets,quest,catalog);
        using(var save=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default)){save.Commit();account=save.ProposedAccount;assets=save.ProposedAssets;}
        var room=definition.Rooms.Single(r=>r.MapId==76155);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[9],definition)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=9,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        return new(){Store=store,Path=path,Account=account,Assets=assets,Run=run,Quests=catalog};
    }
    private static async Task Transaction()
    {
        var f=await New();var original=f.Context;var report=f.Report();long revision=f.Assets.Revision;
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(f.Run,3,1));
        async Task Deny(CommandContext context,LocalDungeonDeathCommand request)
        {var effect=await f.Combat().ExecuteAsync(request,context,default);Check.True(effect.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)effect.Outcome!).Result);}
        foreach(int offset in new[]{30,68})
        {var changed=report.CompleteBody.ToArray();changed[offset]=offset==30?(byte)1:(byte)0;await Deny(f.Context,report with {CompleteBody=changed.ToImmutableArray()});}
        var wrongOwner=report.CompleteBody.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wrongOwner.AsSpan(4),f.Account.Selected!.Id);
        await Deny(f.Context,report with {ReportedOwnerKey=f.Account.Selected.Id,CompleteBody=wrongOwner.ToImmutableArray()});
        foreach(var noopRun in new[]{f.Run with {Phase=LocalDungeonPhase.Loading},f.Run with {Epoch=f.Run.Epoch+1}})
        {
            var loadingCtx=f.Context with {Snapshot=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),noopRun)}};
            var noop=await f.Combat().ExecuteAsync(report,loadingCtx,default);Check.True(noop.Prepared is null);Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)noop.Outcome!).Result);
        }
        foreach(var run in new[]{f.Run with {Definition=f.Run.Definition! with {MazeIndex=0}},f.Run with {Room=f.Run.Room! with {MapId=76154}},
            f.Run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}})
            await Deny(f.Context with {Snapshot=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}},report);
        var absent=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        var noQuest=f.Account with {Selected=absent,Characters=[absent]};
        await Deny(f.Context with {Snapshot=f.Context.Snapshot with {Modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalAccountSnapshot),noQuest)}},report);
        var prepared=await f.Combat().ExecuteAsync(report,f.Context,default);Check.True(prepared.Prepared is not null);prepared.Prepared!.Dispose();
        Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER frost_fail BEFORE UPDATE OF receipts_json ON local_character_receipts WHEN NEW.receipts_json<>OLD.receipts_json BEGIN SELECT RAISE(ABORT,'frost rollback'); END";sql.ExecuteNonQuery();}
        await Deny(f.Context,report);Check.True(f.Run.DeadActors.IsEmpty);
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER frost_fail";sql.ExecuteNonQuery();}
        var before=f.Account.Selected!;var accepted=(LocalDungeonCombatOutcome)f.Apply(await f.Combat().ExecuteAsync(report,f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,accepted.Result);Check.True(f.Run.ClearedRooms.Contains((2,1)));Check.True(!f.Run.DungeonCleared);
        Check.Equal(before.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[3148].Remaining[0]);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,checked((ushort)report.ActorKey));
        Check.True(committed.RoomCleared);Check.True(!committed.DungeonCleared);Check.Equal(0U,committed.ExperienceAward);
        Check.Equal(76156U,LocalDungeonNavigation.Destination(f.Run,3,1).MapId);
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await f.Combat().ExecuteAsync(report,f.Context,default)).Outcome!).Result);
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,cold));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Combat().ExecuteAsync(report,original,default));
    }
    private sealed record Seed : SessionCommand;
    private sealed record SeedOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticFrostGateSetup";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class Executor(Fixture fixture) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed?ValueTask.FromResult(new CommandEffect("Setup",new SeedOutcome(fixture)))
                :new LocalDungeonCombatExecutor(fixture.Store,fixture.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),fixture.Executor(),true,new NoDrops()).ExecuteAsync(command,context,token);
    }
    private static async Task Tcp(bool actual)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));Fixture? fixture=null;
        var bootstrap=new DeferredExecutor();await using var owner=new GameSession(8,bootstrap);fixture=await New(owner.Id,actual);bootstrap.Inner=new Executor(fixture);
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(fixture.Store,[],()=>server!.GamePort);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalDungeonCombatModule.Routes(entry.Routes(),fixture.Quests),false),sink,NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new Seed(),deadline.Token);
            byte[] move=new byte[100];move[0]=3;move[1]=1;
            await LocalEntryTests.Send(client,45,move,1);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(client,1,45,1)).Body);
            var report=fixture.Report();await LocalEntryTests.Send(client,39,report.CompleteBody.ToArray(),2);
            ushort actor=checked((ushort)report.ActorKey);Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,2)).Body);
            await LocalEntryTests.Send(client,120,[],3);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,3)).Body);
            await LocalEntryTests.Send(client,45,move,4);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,4)).Body);
            var start=(await LocalEntryTests.ReadExpected(client,0,29,4)).Body;Check.Equal(76156U,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(14)));
            await LocalEntryTests.ReadExpected(client,0,36,4);
            Check.Equal(76156U,owner.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
            Check.Equal(1U,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Active[3148].Remaining[0]);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);Check.Equal(1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
        }
        finally{client.Dispose();await server.DisposeAsync();}
    }
    private sealed class DeferredExecutor : ICommandExecutor
    {public ICommandExecutor Inner=null!;public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>Inner.ExecuteAsync(command,context,token);}
}
