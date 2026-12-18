using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Protocol;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task AventusApproachRoom()
    {
        var (terminal,quests)=AventusDefinition();
        var room=new LocalDungeonRoom(0,1,100003319,[new(1,100,0),new(2,100,0),new(3,100,0)]){Gates=2};
        var definition=terminal with {Start=room,Rooms=[room,terminal.Start with {Gates=8}]};
        await using var f=await Seed("aventus-approach",room,quests:quests,dungeonId:definition.Id);
        f.Run=f.Run with {Definition=definition,Room=room,Gate=197,InitializedRooms=[(room.X,room.Y)]};
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,quests,true);
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);
        for(int index=0;index<3;index++)
        {
            await Kill(f,(ushort)(first+index));
            Check.Equal(index==2,f.Run.ClearedRooms.Contains((room.X,room.Y)));
            Check.True(!f.Run.DungeonCleared);
            if(index<2)Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(f.Run,0,0));
        }
        var committed=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,(ushort)(first+2));
        Check.True(committed.RoomCleared&&!committed.DungeonCleared);
        var moved=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(new LocalDungeonMoveCommand(0,0),f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonStatus.RoomStarted,moved.Result);Check.Equal(100003323U,f.Run.Room!.MapId);
    }

    private static Task ActualAventusStoryResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1<<20).Entries;
        var maps=resources.ReadIndex("map",1<<20).Entries;
        var monsters=resources.ReadIndex("monster",1<<20).Entries;
        var aics=resources.ReadIndex("aicharacter",1<<20).Entries;
        var raw=LocalDungeonCatalog.ParseDefinition(100002484,resources.ReadText(dungeons[100002484],1<<20),
            id=>resources.ReadText(maps[id],1<<20),id=>monsters.ContainsKey(id),0,true,id=>aics.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters).Lookup)!;
        var definition=new LocalDungeonCinematicBindings(resources).Bind(raw);
        Check.Equal(100003319U,definition.Start.MapId);Check.Equal(3,definition.Start.Monsters.Length);
        var character=TownRouteCatalogTests.Character(100);var emptyQuests=new LocalGameplayRulesTests.QuestCatalog([]);
        foreach(var approach in LocalDungeonNavigation.OrderedRooms(definition).Where(r=>r.MapId!=100003323))
        {
            var before=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,197,[definition.Id],definition){Room=approach};
            ushort approachFirst=LocalDungeonNavigation.ActorBase(before);
            var after=before with {DeadActors=Enumerable.Range(0,approach.Monsters.Length).Select(i=>checked((ushort)(approachFirst+i))).ToImmutableHashSet()};
            Check.True(LocalDungeonCombatRules.ClearsRoomAfterDeath(character,emptyQuests,before,after,approach,approach.Monsters[^1],false));
        }
        Console.WriteLine("Aventus actual ordinary rooms: "+string.Join(",",definition.Rooms.Where(r=>r.MapId!=100003323).Select(r=>r.MapId)));
        var room=definition.Rooms.Single(r=>r.MapId==100003323);
        Check.True(definition.QuestConnections.SetEquals([12424]));
        Check.True(room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109012976,109012883,109012884,109012887,109012888,109013064,75099}));
        Check.True(room.Monsters.All(m=>m.Level==100));
        Check.True(room.CinematicLayer!.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109013004,75099}));
        Check.True(room.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{1,2,3,4,6}));
        Check.True(room.CinematicDestroys.All(r=>r is {Movie:12976,TriggerIndex:0}&&r.Hash.Length==64));
        Check.True(definition.ResourceHash!=raw.ResourceHash);
        Check.True(!LocalWisdomStory.Layer(definition,room));
        Check.True(LocalAventusStory.Layer(definition,room));
        Check.True(!LocalAventusStory.Layer(definition with {QuestConnections=[12423]},room));
        Check.True(!LocalAventusStory.Layer(definition,room with {CinematicLayer=room.CinematicLayer! with {MapId=100003347}}));
        Check.True(!room.Monsters[5].BlocksRoom&&!room.Monsters[6].BlocksRoom&&room.Monsters.Take(5).All(m=>m.BlocksRoom));
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,197,[definition.Id],definition){Room=room};
        ushort first=LocalDungeonNavigation.ActorBase(run);
        Check.Equal(first+7,(int)LocalDungeonNavigation.ActorBase(run with {Room=room.CinematicLayer}));
        var allDead=run with {DeadActors=Enumerable.Range(0,room.Monsters.Length).Select(i=>(ushort)(first+i)).ToImmutableHashSet()};
        Check.True(!LocalDungeonCombatRules.ClearsRoomAfterDeath(character,emptyQuests,run,allDead,room,room.Monsters[0],false));
        var unbound=run with {Room=room with {CinematicLayer=null}};
        Check.True(!LocalDungeonCombatRules.ClearsRoomAfterDeath(character,emptyQuests,unbound,allDead,unbound.Room!,room.Monsters[0],false));
        return Task.CompletedTask;
    }
    private static (LocalDungeonDefinition Definition,ILocalQuestCatalog Quests) AventusDefinition()
    {
        var layer=new LocalDungeonRoom(0,0,100003348,[new(109013004,100,0),new(75099,100,0)]);
        var room=new LocalDungeonRoom(0,0,100003323,[new(109012976,100,3),new(109012883,100,0),
            new(109012884,100,0),new(109012887,100,0),new(109012888,100,0),new(109013064,100,0,false),new(75099,100,3,false){Dummy=true}])
            {CinematicLayer=layer,CinematicDestroys=new byte[]{1,2,3,4,6}.Select(index=>new LocalDungeonCinematicDestroyRule(index,12976,0,new('B',64))).ToImmutableArray()};
        var definition=new LocalDungeonDefinition(100002484,100,0,0,0,room)
            {Rooms=[room],ResourceHash=new('A',64),QuestConnections=[12424],DisableDrops=true};
        var quest=LocalQuestCatalog.Parse(12424,LocalGameplayRulesTests.MeetNpc
            .Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","100003323\n[/int data]",StringComparison.Ordinal)
            +"[dungeon info]\n100002484 -1\n[/dungeon info]\n");
        return (definition,new LocalGameplayRulesTests.QuestCatalog(quest));
    }
    private static async Task AventusStoryFlow()
    {
        foreach(bool deferred in new[]{true,false})
        {
            var (definition,quests)=AventusDefinition();
            definition=definition with {DisableDrops=false};
            var room=definition.Start;var quest=quests.Get(12424)!;
            var drops=DungeonDropResourceTests.StoryDrops(definition);
            var materials=LocalAwakeningMaterialDropCatalog.Parse(AwakeningMaterialResourceTests.Source(),
                LocalAwakeningMaterialDropCatalog.PrepareIds.Select(DungeonDropIntegrationTests.SealTemplate),[definition]);
            await using var f=await Seed("aventus-story",room,quests:quests,dungeonId:definition.Id);
            f.Run=f.Run with {Definition=definition,Room=room,Gate=197};
            var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
            async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
                =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
            ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
            var move=new LocalDungeonMoveCommand(0,0){Layer=true,Sequence=170};
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death((ushort)(boss+1),f.Account.Selected!.Id))).Outcome!).Result);
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report((ushort)(boss+1),ushort.MaxValue,7))).Outcome!).Result);
            Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(boss,f.Account.Selected.Id))).Result);
            if(deferred)
            {
                Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(move)).Result);
                Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,170))).Result);
                Check.True(!(await Navigate(move with {Sequence=171})).Apply);
                Check.Equal((ushort)170,f.Run.PendingWisdomLayer!.Sequence);
                long before=f.Assets.Revision;
                await Sql(f,"CREATE TRIGGER aventus_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='battle rollback'");
                Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(boss,f.Account.Selected.Id))).Outcome!).Result);
                await Sql(f,"DROP TRIGGER aventus_abort");
                Check.Equal(before,f.Assets.Revision);Check.True(!f.Run.DeadActors.Contains(boss));
                Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,170))).Result);
            }
            await Kill(f,boss);
            Check.True(!f.Run.DungeonCleared&&!f.Run.ClearedRooms.Contains((0,0)));
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12424].Remaining[0]);
            Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(Guid.NewGuid(),170))).Result);
            Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,169))).Result);
            var enter=await Navigate(deferred?new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,170):move);
            Check.True(enter.Result==LocalDungeonStatus.RoomStarted,enter.Result+": "+enter.Reason);
            Check.Equal(100003348U,f.Run.Scene!.MapId);
            ushort inner=LocalDungeonNavigation.SceneActorBase(f.Run);
            Check.Equal(boss+7,(int)inner);
            long beforeProxy=f.Assets.Revision;
            var proxy=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report((ushort)(boss+5),ushort.MaxValue,7))).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,proxy.Result);Check.True(!proxy.Apply);Check.Equal(beforeProxy,f.Assets.Revision);
            Check.True(!f.Run.DeadActors.Contains((ushort)(boss+5)));
            Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(inner,f.Account.Selected.Id))).Outcome!).Result);
            await Navigate(new LocalDungeonLoadedCommand());
            Check.True(f.Run.InCinematicLayer);
            var back=new LocalDungeonMoveCommand(0,0){Layer=true,Sequence=180};
            if(deferred)Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(back)).Result);
            var innerCombat=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
                new Exp(),navigation,true,drops,materialDrops:materials);
            var death=Death(inner,f.Account.Selected!.Id);
            var kill=(LocalDungeonCombatOutcome)f.Apply(await innerCombat.ExecuteAsync(death,f.Context,default)).Outcome!;
            Check.True(kill.Result==LocalDungeonCombatStatus.Accepted,kill.Reason??kill.Status);
            var revisionAfterInner=f.Assets.Revision;
            var replayed=(LocalDungeonCombatOutcome)f.Apply(await innerCombat.ExecuteAsync(death,f.Context,default)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Replay,replayed.Result);
            Check.Equal(revisionAfterInner,f.Assets.Revision);
            Check.True(!f.Run.DungeonCleared);
            Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12424].Remaining[0]);
            Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(inner,f.Account.Selected!.Id))).Result);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(deferred?new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,180):back)).Result);
            Check.Equal(100003323U,f.Run.Scene!.MapId);
            await Navigate(new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(move with {Sequence=181})).Result);
            // The movie's actors and dummy are zero-reward removals, not kills.
            foreach(int index in deferred?new[]{2,3,1,4}:new[]{5,6,2,3,1,4})
            {
                var cleanup=Report(checked((ushort)(boss+index)),ushort.MaxValue,7);
                if(index==4)
                {
                    long before=f.Assets.Revision;
                    await Sql(f,"CREATE TRIGGER aventus_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='final movie rollback'");
                    Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!).Result);
                    await Sql(f,"DROP TRIGGER aventus_abort");
                    Check.Equal(before,f.Assets.Revision);Check.True(!f.Run.DungeonCleared);
                    Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12424].Remaining[0]);
                }
                var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,cleanup)).Outcome!;
                Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??result.Status);
                Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);
                if(index!=4)Check.True(!f.Run.DungeonCleared);
            }
            Check.True(f.Run.DungeonCleared);Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12424].Remaining[0]);
            long revision=f.Assets.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Report((ushort)(boss+4),ushort.MaxValue,7))).Outcome!).Result);
            Check.Equal(revision,f.Assets.Revision);
            var cold=await(await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
            LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,cold,quest,f.Quests,f.Run,f.Account);
            Check.Equal(5U,LocalDungeonSettlementRules.RewardWeight(f.Account,cold,f.Run));
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,new LocalDungeonTryConfirmPendingCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        }
    }
    private static async Task AventusStoryTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var (definition,quests)=AventusDefinition();
        await using var f=await Seed("aventus-tcp",definition.Start,quests:quests,dungeonId:definition.Id,owner:owner.Id);
        f.Run=f.Run with {Definition=definition,Room=definition.Start,Gate=197};
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run),inner=(ushort)(boss+7);
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,quests,true);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),navigation,true);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            foreach(bool returning in new[]{false,true})
            {
                ushort sequence=returning?(ushort)40:(ushort)20;
                byte[] move=new byte[64];move[10]=1;
                await LocalEntryTests.Send(client,45,move,sequence);
                await LocalEntryTests.Send(client,120,[],(ushort)(sequence+1));
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,(ushort)(sequence+1))).Body);
                Check.Equal(sequence,owner.Snapshot.Get<LocalDungeonState>()!.PendingWisdomLayer!.Sequence);
                ushort deathSequence=(ushort)(sequence+2);
                await LocalEntryTests.Send(client,39,Death(returning?inner:boss,f.Account.Selected!.Id).CompleteBody.ToArray(),deathSequence);
                await LocalEntryTests.ReadExpected(client,0,38,deathSequence);await LocalEntryTests.ReadExpected(client,0,37,deathSequence);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
                var scene=await LocalEntryTests.ReadExpected(client,0,29,sequence);
                Check.Bytes([0,0,returning?(byte)2:(byte)1],scene.Body.AsSpan(0,3).ToArray());
                if(returning){Check.Equal((byte)0,scene.Body[13]);Check.Equal(16,scene.Body.Length);}
                else
                {
                    Check.Equal((byte)1,scene.Body[13]);Check.Equal(100003348U,BinaryPrimitives.ReadUInt32LittleEndian(scene.Body.AsSpan(14)));
                    Check.Equal((byte)2,scene.Body[18]);Check.Equal(inner,BinaryPrimitives.ReadUInt16LittleEndian(scene.Body.AsSpan(25)));
                }
                await LocalEntryTests.ReadExpected(client,0,36,sequence);
                var run=owner.Snapshot.Get<LocalDungeonState>()!;
                Check.True(run.InCinematicLayer!=returning&&run.PendingWisdomLayer is null&&!run.DungeonCleared);
                if(!returning)
                {
                    await LocalEntryTests.Send(client,39,Report((ushort)(boss+5),ushort.MaxValue,7).CompleteBody.ToArray(),70);
                    await LocalEntryTests.Send(client,120,[],71);
                    Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,71)).Body);
                    Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains((ushort)(boss+5)));
                }
                ushort loadedSequence=(ushort)(sequence+3);
                await LocalEntryTests.Send(client,37,new byte[8],loadedSequence);
                foreach(var (cls,opcode) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                    await LocalEntryTests.ReadExpected(client,cls,opcode,loadedSequence);
            }
            var current=owner.Snapshot.Get<LocalDungeonState>()!;var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var cold=await f.Store.ReadAssetsAsync(account,deadline.Token);
            LocalDungeonCombatRules.ReadCommittedDeath(account,cold,current,current.Room!,boss);
            LocalDungeonCombatRules.ReadCommittedDeath(account,cold,current,current.Room!.CinematicLayer!,inner);
            Check.Equal(1U,account.Selected!.Gameplay.Quests.Active[12424].Remaining[0]);
        }
        finally{client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);}
    }

}
