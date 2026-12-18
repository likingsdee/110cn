using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static Task WisdomStorySynthetic()=>WisdomStorySynthetic(false);
    private static Task WisdomStorySynthetic(bool deferred)
    {
        var (definition,quests)=WisdomStoryDefinition();
        return WisdomStoryFlow(definition,quests,deferred);
    }
    private static (LocalDungeonDefinition,ILocalQuestCatalog) WisdomStoryDefinition()
    {
        var quest=LocalQuestCatalog.Parse(12176,"[grade]\n`[episode]`\n[job]\n`[all]`\n[level]\n96 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100000656\n[/int data]\n[dungeon info]\n100000197 -1\n[/dungeon info]\n[pre required quest]\n12175\n[/pre required quest]");
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest,quest with {Id=12175,Required=[]});
        var start=new LocalDungeonRoom(0,0,100000483,[new(109010636,135,0)],1){Companions=[new(1511,135,5,0)]};
        var middle=new LocalDungeonRoom(1,0,100000484,[new(109010637,135,0)],5);
        var end=new LocalDungeonRoom(2,0,100000485,[new(109011083,135,0)],4)
            {CinematicLayer=new(2,0,100000656,[new(107002770,135,3){Dummy=true}],0)};
        var definition=new LocalDungeonDefinition(100000197,96,0,2,0,start){Rooms=[start,middle,end],
            QuestConnections=ImmutableHashSet.Create((ushort)12176),DisableDrops=true,ResourceHash=new('A',64),BasisLevel=135,
            Client110RelaxedStory=true};
        return (definition,quests);
    }
    private static async Task<Fixture> WisdomStorySeed(LocalDungeonDefinition definition,ILocalQuestCatalog quests,Guid? owner=null)
    {
        var quest=quests.Get(12176)!;
        var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(12175)!);
        var f=await Seed("wisdom-story",definition.Start,quests:fixtureQuests,owner:owner);
        try
        {
            var selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12175,1),
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(12176,new(quest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            f.Run=f.Run with {Definition=definition,Room=definition.Start,Gate=182,RewardLevel=100};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    internal static async Task WisdomStoryFlow(LocalDungeonDefinition definition,ILocalQuestCatalog quests,bool deferred=false)
    {
        await using var f=await WisdomStorySeed(definition,quests);var quest=quests.Get(12176)!;
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        foreach(var room in definition.Rooms.OrderBy(r=>r.X))
        {
            if(room.X!=0)
            {
                var moved=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y));Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??moved.Status);
                await Navigate(new LocalDungeonLoadedCommand());
            }
            if(room.X==2&&deferred)
            {
                var before=f.Assets.Revision;
                // The 110CN relaxed-story flag must not mint a move-only clear
                // that strands the separate terminal without its battle death.
                Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(1,0))).Result);
                Check.Equal(before,f.Assets.Revision);Check.True(!f.Run.ClearedRooms.Contains((2,0)));
                Check.Equal(LocalDungeonStatus.LayerDeferred,(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=21})).Result);
                Check.True(!(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=20})).Apply);
                Check.Equal((ushort)21,f.Run.PendingWisdomLayer!.Sequence);
                Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,21))).Result);
                await Sql(f,"CREATE TRIGGER wisdom_battle_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='battle rollback'");
                Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(LocalDungeonNavigation.ActorBase(f.Run),ushort.MaxValue))).Outcome!).Result);
                await Sql(f,"DROP TRIGGER wisdom_battle_abort");
                Check.Equal(before,f.Assets.Revision);Check.True(!f.Run.InCinematicLayer);
                Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,21))).Result);
            }
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)await Kill(f,checked((ushort)(first+i)));
        }
        Check.True(!f.Run.DungeonCleared);Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[12176].Remaining[0]);
        var battle=f.Run.Room!;ushort battleActor=LocalDungeonNavigation.ActorBase(f.Run);
        if(deferred)
        {
            Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(Guid.NewGuid(),21))).Result);
            Check.Equal(LocalDungeonStatus.LayerSkipped,(await Navigate(new LocalDungeonDrainWisdomLayerCommand(f.Run.RunId,20))).Result);
            // Leaving clears the pending request; returning to the cleared room
            // still permits the ordinary, death-first layer transition.
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(1,0))).Result);
            Check.True(f.Run.PendingWisdomLayer is null);await Navigate(new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0))).Result);
            await Navigate(new LocalDungeonLoadedCommand());
        }
        var layer=await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=21});
        Check.True(layer.Result==LocalDungeonStatus.RoomStarted,layer.Reason??layer.Status);
        Check.Equal(100000656U,f.Run.Scene!.MapId);ushort terminal=LocalDungeonNavigation.SceneActorBase(f.Run);
        Check.Equal((ushort)(battleActor+1),terminal);
        var report=Death(terminal,ushort.MaxValue);
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)(await Combat(f,report)).Outcome!).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=21})).Result);
        await Sql(f,"CREATE TRIGGER wisdom_story_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='story rollback'");
        var failed=f.Apply(await Combat(f,report));Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)failed.Outcome!).Result);
        Check.True(!f.Run.DeadActors.Contains(terminal));Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[12176].Remaining[0]);
        await Sql(f,"DROP TRIGGER wisdom_story_abort");
        var completed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
        Check.True(completed.Result==LocalDungeonCombatStatus.Accepted,completed.Reason??completed.Status);
        Check.Equal(0U,completed.ExperienceAward);Check.True(completed.Drops.IsEmpty&&f.Run.DungeonCleared);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[12176].Remaining[0]);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Assets.Revision);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected,f.Assets,quest,f.Quests,f.Run,f.Account);
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,f.Run.Scene!,terminal).ScriptedRemoval);
        // The native movie may return to the cached battle scene. Its terminal
        // receipt remains the settlement owner, and the layer cannot reopen.
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=22})).Result);
        await Navigate(new LocalDungeonLoadedCommand());
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(2,0){Layer=true,Sequence=23})).Result);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(terminal,f.Account.Selected.Id))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }

    private static async Task WisdomStoryDeferredTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var (definition,quests)=WisdomStoryDefinition();await using var f=await WisdomStorySeed(definition,quests,owner.Id);
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,quests,true);
        foreach(var room in definition.Rooms.OrderBy(r=>r.X))
        {
            if(room.X!=0)
            {
                f.Apply(await navigation.ExecuteAsync(new LocalDungeonMoveCommand(room.X,room.Y),f.Context,deadline.Token));
                f.Apply(await navigation.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,deadline.Token));
            }
            if(room.X!=2)await Kill(f,LocalDungeonNavigation.ActorBase(f.Run));
        }
        ushort battle=LocalDungeonNavigation.ActorBase(f.Run);long revision=f.Assets.Revision;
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
            byte[] move=new byte[64];move[0]=2;move[10]=1;
            foreach(ushort sequence in new ushort[]{20,22})
            {
                await LocalEntryTests.Send(client,45,move,sequence);
                await LocalEntryTests.Send(client,120,[],(ushort)(sequence+1));
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,(ushort)(sequence+1))).Body);
            }
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.InCinematicLayer);
            await LocalEntryTests.Send(client,39,Death(battle,f.Account.Selected!.Id).CompleteBody.ToArray(),24);
            await LocalEntryTests.ReadExpected(client,0,38,24);await LocalEntryTests.ReadExpected(client,0,37,24);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,20)).Body);
            var scene=await LocalEntryTests.ReadExpected(client,0,29,20);
            Check.Bytes([2,0,1],scene.Body.AsSpan(0,3).ToArray());Check.Equal((byte)1,scene.Body[13]);
            Check.Equal(100000656U,BinaryPrimitives.ReadUInt32LittleEndian(scene.Body.AsSpan(14)));
            Check.Equal((byte)1,scene.Body[18]);
            Check.Equal((ushort)(battle+1),BinaryPrimitives.ReadUInt16LittleEndian(scene.Body.AsSpan(25)));
            await LocalEntryTests.ReadExpected(client,0,36,20);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(run.InCinematicLayer&&run.PendingWisdomLayer is null&&!run.DungeonCleared);
            Check.Equal(100000656U,run.Scene!.MapId);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var cold=await f.Store.ReadAssetsAsync(account,deadline.Token);
            LocalDungeonCombatRules.ReadCommittedDeath(account,cold,run,run.Room!,battle);
            Check.Equal(LocalDungeonStatus.LayerSkipped,((LocalDungeonOutcome)(await owner.SubmitAsync(new LocalDungeonDrainWisdomLayerCommand(run.RunId,20),deadline.Token)).Outcome!).Result);
            await LocalEntryTests.Send(client,37,new byte[8],25);
            foreach(var (cls,opcode) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                await LocalEntryTests.ReadExpected(client,cls,opcode,25);
            await LocalEntryTests.Send(client,120,[],26);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,26)).Body);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        }
        finally
        {
            client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
            Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
        }
    }
}
