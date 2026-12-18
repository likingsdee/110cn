using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> CinematicFullCases()
    {
        yield return("Training room5000 actual load and duplicate keep practice active until town return",TrainingRoomLoad);
        yield return("Dungeon cinematic actual PVF all prepared graphs bind unique movie destroys and quest3171 real TCP reaches settlement",()=>CinematicTcp(true));
        yield return("Temple peak3204 delayed movie227 removes final dummy and completes map objective",()=>TemplePeakCinematic(3204));
        yield return("Return ground3206 movie217 enters settlement without C117 and preserves rollback replay",()=>TemplePeakCinematic(3206));
        yield return("Explore graveyard3243 movie314 enters settlement without C117 and preserves rollback replay",()=>TemplePeakCinematic(3243));
        yield return("First-awakening actual PVF movie5108 room57791 and movie5112 transit53663 reach53545 without black screen",AwakeningEntryCinematic);
        yield return("Ruel3232 actual PVF movie303 visible spider deaths open the first room",()=>RuelEscortOpening(true));
        yield return("First-awakening non-transfer movie room exits cinematic layer by ordinary MOVE_MAP to 53545",AwakeningNonTransferLayerExit);
        yield return("Captive believer3198 actual movie202 ACT destruction commits zero credit and opens penultimate room",CaptiveBelieverCinematic);
        yield return("Dungeon cinematic actual PVF mushroom garden156 quest3452 layered room toggles in and back without freeze",MushroomGardenLayer);
        yield return("Actual Sky tower maze5 combat layer and mixed-origin receipts settle with disjoint actor ranges",ActualSkyTowerSettlement);
    }
    private static async Task CaptiveBelieverCinematic()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var quest=quests.Get(3198)!;
        var character=TownRouteCatalogTests.Character(26,quest.Required.SelectMany(g=>g).ToArray());
        character=character with {Gameplay=character.Gameplay with {Initialized=true,Quests=character.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var definition=new LocalDungeonCatalog(resources,quests).GetForCharacter(4,21,character,quest.Id,[quest.Id])
            ??throw new InvalidDataException("Quest3198 maze unavailable");
        var room=definition.Rooms.Single(r=>r.MapId==53363);
        Check.Equal(10,room.Monsters.Length);Check.Equal(61103U,room.Monsters[9].Code);
        Check.Equal(1,room.CinematicDestroys.Length);Check.True(room.CinematicDestroys[0] is {Index:9,Movie:202,TriggerIndex:null});
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(new[]{quest}.Concat(quest.Required.SelectMany(g=>g).Distinct().Select(id=>quests.Get(id)!)).ToArray());
        await using var f=await Seed("captive-believer3198",room,quests:fixtureQuests);
        var selected=f.Account.Selected! with {Level=26,Gameplay=f.Account.Selected!.Gameplay with {Quests=character.Gameplay.Quests}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=4,RewardLevel=26,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        var report=CinematicReport(f,9);
        CombatRejected(await Combat(f,CinematicReport(f,8)),"Reason7 must not remove another ordinary spawn");
        await Sql(f,"CREATE TRIGGER captive_destroy_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientCinematicDestroy/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='captive destroy rollback'; END IF; END");
        CombatRejected(await Combat(f,report),"Failed destruction cannot remove blocker");Check.True(f.Run.DeadActors.IsEmpty);
        await Sql(f,"DROP TRIGGER captive_destroy_fail");
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);
        Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);Check.True(!f.Run.ClearedRooms.Contains((3,0)));
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(73,1)}),"Changed destruction replay");
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int i=0;i<9;i++)await Kill(f,(ushort)(first+i));
        Check.True(f.Run.ClearedRooms.Contains((3,0)));Check.True(!f.Run.DungeonCleared);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        var proof=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,(ushort)(first+9));
        Check.True(proof.ScriptedRemoval);Check.Equal(0U,proof.ExperienceAward);
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        var move=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonMoveCommand(4,0){Sequence=100},f.Context,default)).Outcome!;
        Check.True(move.Result==LocalDungeonStatus.RoomStarted,move.Reason??move.Status);Check.Equal(53364U,f.Run.Room!.MapId);
    }
    private static async Task TemplePeakCinematic(ushort questId)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var quest=quests.Get(questId)!;
        bool graveyard=questId==3243;byte level=graveyard?(byte)36:(byte)28;int terminalIndex=graveyard?1:0;
        var character=TownRouteCatalogTests.Character(level,quest.Required.SelectMany(g=>g).ToArray());
        character=character with {Gameplay=character.Gameplay with {Initialized=true,Quests=character.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var definition=new LocalDungeonCatalog(resources,quests).GetForCharacter(graveyard?(byte)11:(byte)4,questId switch {3204=>24U,3243=>35U,_=>25U},character,quest.Id,[quest.Id])
            ??throw new InvalidDataException($"Quest{questId} maze unavailable");
        var room=definition.Rooms.Single(r=>r.MapId==(questId switch {3204=>53486U,3243=>91428U,_=>53500U}));
        Check.Equal(graveyard?2:1,room.Monsters.Length);Check.True(room.Monsters[terminalIndex] is {Dummy:true,Type:3});
        Check.Equal(graveyard?70216U:260U,room.Monsters[terminalIndex].Code);
        Check.Equal(1,room.CinematicDestroys.Length);Check.Equal((byte)terminalIndex,room.CinematicDestroys[0].Index);
        Check.True(room.CinematicDestroys[0].TriggerIndex is null);Check.Equal(questId switch {3204=>227U,3243=>314U,_=>217U},room.CinematicDestroys[0].Movie);
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(new[]{quest}.Concat(quest.Required.SelectMany(g=>g).Distinct().Select(id=>quests.Get(id)!)).ToArray());
        await using var f=await Seed("hidden-terminal"+questId,room,quests:fixtureQuests,owner:owner.Id);
        var selected=f.Account.Selected! with {Level=level,Gameplay=f.Account.Selected!.Gameplay with {Quests=character.Gameplay.Quests}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=graveyard?(byte)11:(byte)4,RewardLevel=level,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        var report=CinematicReport(f,terminalIndex);
        if(graveyard)
        {
            Check.True(!room.Monsters[0].BlocksRoom);
            Check.True(LocalDungeonSettlementRules.CinematicClearSupported(f.Run));
            Check.True(!LocalDungeonSettlementRules.CinematicClearSupported(f.Run with {Definition=definition with {QuestConnections=[3244]}}));
            Check.True(!LocalDungeonSettlementRules.CinematicClearSupported(f.Run with {Room=room with {CinematicDestroys=[room.CinematicDestroys[0] with {Index=0}]}}));
            CombatRejected(await Combat(f,CinematicReport(f,0)),"Friendly monster is not the movie terminal");
        }
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonCinematicClearCommand())).Result);
        await Sql(f,"CREATE TRIGGER temple_destroy_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientCinematicDestroy/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='temple rollback'; END IF; END");
        CombatRejected(await Combat(f,report),"Failed movie commit must preserve objective");
        Check.True(f.Run.DeadActors.IsEmpty);Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[questId].Remaining.Single());
        await Sql(f,"DROP TRIGGER temple_destroy_fail");
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);
        Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);
        Check.True(f.Run.DungeonCleared);Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[questId].Remaining.Single());
        if(graveyard)Check.True(!f.Run.DeadActors.Contains(LocalDungeonNavigation.ActorBase(f.Run)),"Friendly monster must remain alive");
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(73,1)}),"Changed movie replay");
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        ushort terminalActor=checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+terminalIndex));
        var proof=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,terminalActor);
        Check.True(proof.ScriptedRemoval);Check.Equal(0U,proof.ExperienceAward);
        await Sql(f,"CREATE TRIGGER temple_entry_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-settlement%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='temple entry rollback'; END IF; END");
        var failedEntry=await Execute(f,new LocalDungeonCinematicClearCommand());
        Check.True(failedEntry.Result==LocalDungeonSettlementStatus.PersistenceFailure,failedEntry.Reason??failedEntry.Status);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));
        await Sql(f,"DROP TRIGGER temple_entry_fail");
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            await LocalEntryTests.Send(client,39,report.CompleteBody.ToArray(),1);
            ushort actor=terminalActor;
            Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,1)).Body);
            byte[] confirmation=[1,1,(byte)actor,(byte)(actor>>8)];
            Check.Bytes(confirmation,(await LocalEntryTests.ReadExpected(client,0,115,1)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,1)).Body);
            // The generic scripted confirmation then replays the same committed entry.
            Check.Bytes(confirmation,(await LocalEntryTests.ReadExpected(client,0,115,1)).Body);
            await LocalEntryTests.Send(client,120,[],2);await LocalEntryTests.ReadExpected(client,1,120,2);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            f.Settlement=owner.Snapshot.Get<LocalDungeonSettlementState>();
        }
        finally{client.Dispose();await server.DisposeAsync();}

        revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,new LocalDungeonCinematicClearCommand())).Result);
        Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Confirmation(terminalActor,f.Account.Selected!.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);

    }
    private static async Task AwakeningEntryCinematic()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var quest=quests.Get(3370)!;const byte grow=3;
        var character=TownRouteCatalogTests.Character(100,quest.Required.SelectMany(g=>g).ToArray()) with {Job=0};
        character=character with {Gameplay=character.Gameplay with {Initialized=true,
            Progression=character.Gameplay.Progression with {GrowType=grow},
            Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var definition=new LocalDungeonCatalog(resources,quests).GetForCharacter(7,7123,character,quest.Id,[quest.Id])
            ??throw new InvalidDataException("Berserker quest3370 maze was not selected");
        var room=definition.Rooms.Single(r=>r.MapId==57791);
        Check.Equal(8,room.Monsters.Length);Check.Equal(1,room.CinematicDestroys.Length);
        Check.True(room.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{2}));
        Check.True(room.CinematicDestroys.All(r=>r.Movie==5108&&r.TriggerIndex is null&&r.Hash.Length==64));
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(new[]{quest}.Concat(quest.Required.SelectMany(g=>g).Distinct().Select(id=>quests.Get(id)!)).ToArray());
        await using var f=await Seed("awakening-movie5108",room,quests:fixtureQuests);
        var selected=f.Account.Selected! with {Level=character.Level,Job=character.Job,
            Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=grow},Quests=character.Gameplay.Quests}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=7,RewardLevel=100,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        // Reproduce the observed ordering: script removes index2, then seven deaths arrive.
        var report=CinematicReport(f,2);
        await Sql(f,"CREATE TRIGGER awakening_movie_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientCinematicDestroy/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='awakening movie rollback'; END IF; END");
        CombatRejected(await Combat(f,report),"Failed cinematic write cannot remove the blocker");
        Check.True(f.Run.DeadActors.IsEmpty);
        await Sql(f,"DROP TRIGGER awakening_movie_fail");
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(73,1)}),"Changed cinematic replay");
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        foreach(int index in new[]{0,1,3,4,5,6,7})
        {
            Check.True(!f.Run.ClearedRooms.Contains((room.X,room.Y)));
            var death=index<2?Death((uint)(first+index),ushort.MaxValue):Death((uint)(first+index),f.Account.Selected!.Id);
            var committed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death)).Outcome!;
            Check.True(committed.Result==LocalDungeonCombatStatus.Accepted,committed.Reason??committed.Status);
        }
        Check.True(f.Run.ClearedRooms.Contains((room.X,room.Y)));Check.True(!f.Run.DungeonCleared);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.Equal(8,cold.Receipts.Count);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,room,(ushort)(first+2)).ScriptedRemoval);
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        async Task Move(byte x,byte y,bool layer,ushort sequence,LocalDungeonStatus expected)
        {
            var outcome=await Navigate(new LocalDungeonMoveCommand(x,y){Layer=layer,Sequence=sequence});
            Check.True(outcome.Result==expected,outcome.Reason??outcome.Status);
        }
        await Move(3,0,false,100,LocalDungeonStatus.RoomStarted);
        await Move(3,0,true,101,LocalDungeonStatus.Rejected); // Base not yet loaded.
        await Navigate(new LocalDungeonLoadedCommand());
        var source=f.Run.Room!;Check.Equal(57792U,source.MapId);
        Check.True(source.CinematicLayer is {MapId:53663,Monsters.Length:0});
        Check.True(source.ScriptTransfer is {X:3,Y:1,Map:53545});
        Check.Equal(1,source.CinematicDestroys.Length);Check.Equal((byte)1,source.CinematicDestroys[0].Index);
        await Move(3,0,true,102,LocalDungeonStatus.Rejected); // No scene deaths committed.
        var hidden=CinematicReport(f,1);
        var hiddenResult=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,hidden)).Outcome!;
        Check.True(hiddenResult.Result==LocalDungeonCombatStatus.Accepted,hiddenResult.Reason??hiddenResult.Status);
        first=LocalDungeonNavigation.ActorBase(f.Run);
        await Kill(f,first);
        await Move(3,0,true,103,LocalDungeonStatus.Rejected); // Visible scripted death still missing.
        f.Apply(await Combat(f,Death((uint)(first+3),ushort.MaxValue)));
        Check.True(!f.Run.ClearedRooms.Contains((3,0)));Check.True(!f.Run.DeadActors.Contains((ushort)(first+2)));
        var beforeLayer=f.Run;var beforeAssets=f.Assets;
        var staleCharacter=f.Account.Selected!;
        f.Account=f.Account with {Selected=staleCharacter with {Gameplay=staleCharacter.Gameplay with {Quests=LocalQuestState.Empty}}};
        await Move(3,0,true,104,LocalDungeonStatus.Rejected);
        f.Account=f.Account with {Selected=staleCharacter};
        await Move(3,0,true,105,LocalDungeonStatus.RoomStarted);
        Check.True(f.Run.InCinematicLayer);Check.Equal((byte)1,f.Run.TransitionMode);Check.Equal(53663U,f.Run.Scene!.MapId);
        // Read-only navigation may retire the committed receipt delta memo.
        Check.True(LocalItemRules.SameAssets(beforeAssets,f.Assets));Check.Equal(beforeLayer.DeadActors,f.Run.DeadActors);
        await Move(3,1,false,106,LocalDungeonStatus.Rejected); // Transit not loaded.
        await Navigate(new LocalDungeonLoadedCommand());
        await Move(3,0,true,105,LocalDungeonStatus.Rejected); // Replay cannot toggle scenes.
        await Move(3,0,true,107,LocalDungeonStatus.Rejected); // Transit has no return-to-base route.
        await Move(2,0,false,108,LocalDungeonStatus.Rejected); // Exact script destination only.
        var beforeExit=f.Run;var beforeExitAssets=f.Assets;
        await Sql(f,"CREATE TRIGGER awakening_transit_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='transit rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>Move(3,1,false,109,LocalDungeonStatus.Rejected));
        Check.Equal(beforeExit,f.Run);Check.Equal(beforeExitAssets,f.Assets);
        await Sql(f,"DROP TRIGGER awakening_transit_fail");
        await Move(3,1,false,110,LocalDungeonStatus.RoomStarted);
        Check.True(!f.Run.InCinematicLayer);Check.Equal(53545U,f.Run.Scene!.MapId);Check.Equal((byte)0,f.Run.TransitionMode);
        Check.Equal(beforeExit.RunId,f.Run.RunId);Check.Equal(beforeExit.ActorFirst,f.Run.ActorFirst);
        Check.True(!f.Run.ClearedRooms.Contains((3,0)));Check.True(!f.Run.DeadActors.Contains((ushort)(first+2)));
        await Navigate(new LocalDungeonLoadedCommand());
        await Move(2,1,false,111,LocalDungeonStatus.RoomStarted);
        Check.Equal(53546U,f.Run.Scene!.MapId); // The real boss remains to be defeated.
    }
    private static LocalDungeonDeathCommand CinematicReport(Fixture f,int index)
    {
        var report=Death(checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+index)),ushort.MaxValue);
        var body=report.CompleteBody.ToArray();body[68]=7;return report with {CompleteBody=body.ToImmutableArray()};
    }
    private static async Task<Fixture> CinematicFixture(bool actual=false,Guid? owner=null)
    {
        LocalDungeonDefinition? definition=null;ILocalQuestCatalog quests;LocalDungeonRoom room;
        if(actual)
        {
            using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
            var prepared=new LocalQuestCatalog(resources);prepared.Prepare();
            var definitions=new LocalDungeonCatalog(resources,prepared).PreparedDefinitions();Check.True(definitions.Length>900);
            foreach(var d in definitions)foreach(var r in d.Rooms)
            {
                Check.Equal(r.CinematicDestroys.Length,r.CinematicDestroys.Select(rule=>rule.Index).Distinct().Count());
                foreach(var rule in r.CinematicDestroys)
                {
                    Check.True(rule.Index<r.Monsters.Length);Check.True(r.Monsters[rule.Index].AiScriptIndex is null);
                    Check.Equal(64,rule.Hash.Length);Check.True(rule.Movie>0);
                    if(rule.TriggerIndex is {} trigger){Check.True(trigger!=rule.Index);Check.True(r.Monsters[trigger] is {Type:3,Dummy:false});}
                }
            }
            definition=definitions.Single(d=>d.Id==13&&d.MazeIndex==3);room=definition.Rooms.Single(r=>r.MapId==57926);
            Check.Equal(3,room.CinematicDestroys.Length);
            Check.True(room.CinematicDestroys.Any(r=>r.Index==0&&r.Movie==105&&r.TriggerIndex is null));
            Check.True(room.CinematicDestroys.Any(r=>r.Index==1&&r.Movie==106&&r.TriggerIndex==2));
            Check.True(room.CinematicDestroys.Any(r=>r.Index==7&&r.Movie==106&&r.TriggerIndex==2));
            quests=new LocalGameplayRulesTests.QuestCatalog(prepared.Get(3170)!,prepared.Get(3171)!);
        }
        else
        {
            var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
                .Replace("100\n[/int data]","901\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n3 -1\n[/dungeon info]\n");
            quests=new LocalGameplayRulesTests.QuestCatalog(quest);
            room=new(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,3),new(14,1,3){Dummy=true}])
                {CinematicDestroys=[new(0,105,null,new('F',64)),new(2,106,1,new('F',64)),new(3,106,1,new('F',64))]};
        }
        var f=await Seed("cinematic-"+actual,room,quests:quests,owner:owner);
        try
        {
            if(actual)
            {
                var character=f.Account.Selected! with {Level=22,Gameplay=f.Account.Selected!.Gameplay with {Quests=f.Account.Selected.Gameplay.Quests with
                    {Active=f.Account.Selected.Gameplay.Quests.Active.Remove(3170),Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3170,1)}}};
                using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                f.Run=f.Run with {Definition=definition!,Gate=185,Room=room,RewardLevel=22};
            }
            else f.Run=f.Run with {Definition=f.Run.Definition! with {QuestConnections=ImmutableHashSet.Create((ushort)100)}};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task CinematicStorage()
    {
        await using var f=await CinematicFixture();var untouched=f.Account;var assets=f.Assets;
        var request=CinematicReport(f,2);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,request)).Outcome!).Result);
        Check.Equal(untouched,f.Account);Check.Equal(assets,f.Assets);Check.True(f.Run.DeadActors.IsEmpty);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)(await Combat(f,request)).Outcome!).Result);
        var changed=request.CompleteBody.ToArray();changed[^1]=1;
        CombatRejected(await Combat(f,request with {CompleteBody=changed.ToImmutableArray()}),"Changed pending cinematic input");
        f.Apply(await Combat(f,CinematicReport(f,0)));Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);
        await Kill(f,403);var progress=f.Account.Selected!.Gameplay.Progression;
        await Sql(f,"CREATE TRIGGER cinematic_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientCinematicDestroy/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cinematic rollback'; END IF; END");
        CombatRejected(await Combat(f,request),"Cinematic transaction must roll back");Check.True(!f.Run.DeadActors.Contains(404));
        await Sql(f,"DROP TRIGGER cinematic_rollback");
        f.Apply(await Combat(f,request));f.Apply(await Combat(f,CinematicReport(f,3)));
        Check.True(f.Run.DungeonCleared);Check.True(f.Run.PendingBossCleanup.IsEmpty);Check.Equal(progress,f.Account.Selected!.Gameplay.Progression);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(0L,f.Assets.Gold);Check.Equal(4,f.Assets.Receipts.Count);
        Check.Equal(4U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        foreach(ushort actor in new ushort[]{402,404,405})
        {var result=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,actor);Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);}
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)(await Combat(f,request)).Outcome!).Result);
        var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(f.Account,account));Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(account,default)));
        await using var invalid=await CinematicFixture();var report=CinematicReport(invalid,2);var before=invalid.Context;
        var absent=invalid.Account.Selected! with {Gameplay=invalid.Account.Selected!.Gameplay with {Quests=LocalQuestState.Empty}};
        invalid.Account=invalid.Account with {Selected=absent,Characters=[absent]};CombatRejected(await Combat(invalid,report),"Accepted quest is required");
        invalid.Account=before.Snapshot.Get<LocalAccountSnapshot>()!;
        foreach(var run in new[]{invalid.Run with {Phase=LocalDungeonPhase.Loading},invalid.Run with {Epoch=invalid.Run.Epoch+1}})
        {invalid.Run=run;CombatRejected(await Combat(invalid,report),"Current loaded run is required");invalid.Run=before.Snapshot.Get<LocalDungeonState>()!;}
        var wrong=report.CompleteBody.ToArray();wrong[68]=0;CombatRejected(await Combat(invalid,report with {CompleteBody=wrong.ToImmutableArray()}),"Wrong cinematic reason cannot remove a live boss");
    }
    private static async Task CinematicTcp(bool actual)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);await using var f=await CinematicFixture(actual,owner.Id);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        var room=f.Run.Room!;var start=room.CinematicDestroys.Single(r=>r.TriggerIndex is null);int boss=room.CinematicDestroys.First(r=>r.TriggerIndex is not null).TriggerIndex!.Value;
        foreach(var (monster,index) in room.Monsters.Select((m,i)=>(m,i)))
            if(index!=boss&&!room.CinematicDestroys.Any(r=>r.Index==index))await Kill(f,checked((ushort)(first+index)));
        f.Apply(await Combat(f,CinematicReport(f,start.Index)));
        var sink=new MemorySink();TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort sequence=1;
            foreach(var rule in room.CinematicDestroys.Where(r=>r.TriggerIndex is not null))await LocalEntryTests.Send(client,39,CinematicReport(f,rule.Index).CompleteBody.ToArray(),sequence++);
            ushort target=checked((ushort)(first+boss));await LocalEntryTests.Send(client,117,Confirmation(target,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            await LocalEntryTests.ReadExpected(client,0,115,sequence++);
            await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence++)).Body);
            await LocalEntryTests.Send(client,39,Death(target,f.Account.Selected.Id).CompleteBody.ToArray(),sequence);
            int deaths=0;bool entered=false;
            for(int count=0;count<35&&!entered;count++)
            {var packet=await LocalEntryTests.Read(client);Check.Equal((byte)0,packet.Class);if(packet.Opcode==38)deaths++;if(packet.Opcode==31)entered=true;}
            Check.True(entered);Check.Equal(3,deaths);Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.PendingBossCleanup.IsEmpty);
            await LocalEntryTests.Send(client,120,[],++sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome.Contains("Reject",StringComparison.Ordinal)||t.Exception is not null)
            .Select(t=>$"{t.Opcode} {t.Outcome} {t.Detail} {t.Exception}")),error);}
        finally{client.Dispose();await server.DisposeAsync();}
    }
    // Quest3452 Mushroom Garden(156) story start room(0,4)=70193 carries two layered
    // cutscene maps; native client asks MOVE_MAP mode1 and freezes the hidden actor
    // when the server has no CinematicLayer. Real PVF only: the merged scene must be
    // noncombat and the real transition must toggle into 70202 and back to 70193.
    private static async Task MushroomGardenLayer()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definition=new LocalDungeonCatalog(resources,quests).PreparedDefinitions().Single(d=>d.Id==156&&d.MazeIndex==1);
        Check.True(definition.QuestConnections.SetEquals(new ushort[]{3452}));
        var room=definition.Start;
        Check.Equal((byte)0,room.X);Check.Equal((byte)4,room.Y);Check.Equal(70193U,room.MapId);
        Check.True(room.MapAliases.IsEmpty);
        var layer=room.CinematicLayer??throw new InvalidDataException("Mushroom Garden quest3452 room has no cinematic layer");
        Check.Equal(70202U,layer.MapId);Check.Equal((byte)0,layer.X);Check.Equal((byte)4,layer.Y);
        Check.True(layer.Monsters.IsEmpty);
        Check.True(layer.PassiveObjectCodes.SequenceEqual(new uint[]{839,15208,15336,52800,52801,109002770}));
        Check.True(layer.NpcTemplates.IsEmpty);Check.True(layer.ScriptTransfer is null);
        await using var f=await Seed("mushroom-garden-layer",room);
        f.Run=f.Run with {Definition=definition,Room=room,RewardLevel=100,Phase=LocalDungeonPhase.Ready,
            InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),Visited=ImmutableHashSet.Create((room.X,room.Y))};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        var enter=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=1});
        Check.True(enter.Result==LocalDungeonStatus.RoomStarted,enter.Reason??enter.Status);
        Check.True(f.Run.InCinematicLayer);Check.Equal((byte)1,f.Run.TransitionMode);
        Check.Equal(70202U,f.Run.Scene!.MapId);Check.True(f.Run.Scene.Monsters.IsEmpty);
        Check.True(!f.Run.Scene.PassiveObjectCodes.IsEmpty);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(f.Run.InCinematicLayer);Check.True(f.Run.InitializedLayers.Contains((room.X,room.Y)));
        var back=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=2});
        Check.True(back.Result==LocalDungeonStatus.RoomStarted,back.Reason??back.Status);
        Check.True(!f.Run.InCinematicLayer);Check.Equal((byte)2,f.Run.TransitionMode);
        Check.Equal(70193U,f.Run.Scene!.MapId);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.True(!f.Run.InCinematicLayer);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=2})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=3})).Result);
    }
    // 石巨人塔(13) 任务3171 Boss 房 57926 精确绑定回归：复用 LocalDungeonCinematicDestroy.Rule
    // 的现有剧情终端绑定，只有 room 内被冻结为 DESTROY 终端的真实 Type3 非 dummy Boss（50094,
    // idx1）的 reason0 零参与者 owner=FFFF 报文被接受；59521(idx2, 未绑定)、dummy 63821(idx7,
    // Type3 Dummy)、以及错误 map/迷宫/任务/dungeon 的同一报文全部拒绝。
    private static Task GolemStoryBossPreciseBinding()
    {
        var monsters=ImmutableArray.Create(
            new LocalDungeonMonster(33,22,0),
            new LocalDungeonMonster(50094,22,3),
            new LocalDungeonMonster(59521,22,3),
            new LocalDungeonMonster(77,22,0),
            new LocalDungeonMonster(77,22,0),
            new LocalDungeonMonster(77,22,0),
            new LocalDungeonMonster(77,22,0),
            new LocalDungeonMonster(63821,22,3){Dummy=true});
        var room=new LocalDungeonRoom(0,0,57926,monsters){CinematicDestroys=ImmutableArray.Create(
            new LocalDungeonCinematicDestroyRule(1,106,2,new('F',64)),
            new LocalDungeonCinematicDestroyRule(7,106,2,new('F',64)),
            new LocalDungeonCinematicDestroyRule(0,105,null,new('F',64)))};
        var definition=new LocalDungeonDefinition(13,20,3,0,0,room){QuestConnections=ImmutableHashSet.Create((ushort)3171),ResourceHash=new('A',64),ExperienceMultiplier=1};
        var story=Death(checked((ushort)(402+1)),ushort.MaxValue); // 50094: 零参与者 reason0 owner=FFFF
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(story,room,1,definition),"Bound cinematic target 50094 must pass");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+2)),ushort.MaxValue),room,2,definition),"Unbound combat boss 59521 must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+7)),ushort.MaxValue),room,7,definition),"Dummy 63821 is not a story removal here");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+1)),ushort.MaxValue),room with {MapId=99999},1,definition),"Wrong map must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+1)),ushort.MaxValue),room,1,definition with {QuestConnections=ImmutableHashSet.Create((ushort)3170)}),"Wrong quest must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+1)),ushort.MaxValue),room,1,definition with {Id=14,MazeIndex=3}),"Wrong dungeon must be rejected");
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(Death(checked((ushort)(402+1)),ushort.MaxValue),room,1,definition with {MazeIndex=2}),"Wrong maze must be rejected");
        return Task.CompletedTask;
    }
    // 石巨人塔(13) 任务3171 真实 PVF 端到端回归：50094 的 reason0 剧情销毁报文被接受（零奖励、
    // 不推进普通击杀归属），59521 的相同零参与者报文被拒绝；重放同一永久收据仍稳定。
    private static async Task GolemStoryBossActual()
    {
        await using var f=await CinematicFixture(actual:true);
        var room=f.Run.Room!;ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        var story=Death(checked((ushort)(first+1)),ushort.MaxValue); // 50094(idx1) 剧情销毁：零参与者 reason0 owner=FFFF
        var accepted=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,story)).Outcome!;
        Check.True(accepted.Result==LocalDungeonCombatStatus.Accepted,accepted.Reason??accepted.Status);
        Check.Equal(0U,accepted.ExperienceAward);Check.True(accepted.Drops.IsEmpty);
        CombatRejected(await Combat(f,Death(checked((ushort)(first+2)),ushort.MaxValue)),"Unbound combat boss 59521 cannot be a story removal");
        Check.True(!f.Run.DeadActors.Contains((ushort)(first+2)));
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,story)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
    }
}
