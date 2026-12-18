using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static async Task RuelEscortOpening(bool actual)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        using var config=actual?EffectiveConfiguration.Load(Program.Root):null;
        using var resources=actual?new PvfResourceProvider(config!.PvfPath,config.ClientProfilePath):null;
        var quest=LocalQuestCatalog.Parse(3232,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
            .Replace("100\n[/int data]","91337\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n32 -1\n[/dungeon info]\n");
        var room=new LocalDungeonRoom(0,0,91331,[new(420,33,0),new(420,33,0),new(107000152,33,0){BlocksRoom=false}],1)
            {CinematicDestroys=[new(0,303,null,new('F',64)),new(1,303,null,new('F',64))]};
        var definition=new LocalDungeonDefinition(32,31,2,1,0,room){Rooms=[room,new(1,0,91337,[new(1,33,3)],4)],ResourceHash=new('D',64),QuestConnections=[3232]};
        var prerequisites=new List<LocalQuestDefinition>();
        if(actual)
        {
            var catalog=new LocalQuestCatalog(resources!);catalog.Prepare();quest=catalog.Get(3232)!;
            prerequisites.AddRange(quest.Required.SelectMany(g=>g).Distinct().Select(id=>catalog.Get(id)!));
            definition=new LocalDungeonCatalog(resources!,catalog).PreparedDefinitions().Single(d=>d.Id==32&&d.QuestConnections.SetEquals([3232]));
            room=definition.Start;
        }
        Check.Equal(91331U,room.MapId);Check.Equal(3,room.Monsters.Length);Check.Equal(2,room.CinematicDestroys.Length);
        Check.True(room.CinematicDestroys.All(r=>r.Movie==303&&r.Index<2&&r.TriggerIndex is null));Check.True(!room.Monsters[2].BlocksRoom);
        await using var f=await Seed("ruel-opening",room,quests:new LocalGameplayRulesTests.QuestCatalog(new[]{quest}.Concat(prerequisites).ToArray()),owner:owner.Id);
        var selected=f.Account.Selected! with {Level=31,Gameplay=f.Account.Selected!.Gameplay with {Quests=new(
            ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3232,new(quest.Hash,[1],ImmutableHashSet<string>.Empty)),
            ImmutableDictionary<ushort,byte>.Empty.Add(3231,1))}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=definition,Room=room,Gate=4,RewardLevel=31,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort first=LocalDungeonNavigation.ActorBase(f.Run);var report=Death(first,ushort.MaxValue);
        Check.True(LocalDungeonCinematicDestroy.Matches(report,definition,room,0));
        Check.True(!LocalDungeonCinematicDestroy.Matches(report,definition with {QuestConnections=[3233]},room,0));
        Check.True(!LocalDungeonCinematicDestroy.Matches(report,definition with {MazeIndex=1},room,0));
        Check.True(!LocalDungeonCinematicDestroy.Matches(Death((ushort)(first+2),ushort.MaxValue),definition,room,2));
        Check.True(!LocalDungeonCinematicDestroy.Matches(Death(first,f.Account.Selected!.Id),definition,room,0));
        var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await navigation.ExecuteAsync(new LocalDungeonMoveCommand(1,0){Sequence=20},f.Context,default)).Outcome!).Result);
        await Sql(f,"CREATE TRIGGER ruel_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ruel rollback'");
        CombatRejected(await Combat(f,report),"Failed movie removal must preserve both blockers");Check.True(f.Run.DeadActors.IsEmpty);
        await Sql(f,"DROP TRIGGER ruel_rollback");
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        var sink=new MemorySink();server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);using var cancel=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort sequence=1;
            foreach(ushort actor in new[]{first,(ushort)(first+1),first})
            {
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),sequence);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence++)).Body);
                await LocalEntryTests.Send(client,120,[],sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);
                if(actor==first&&sequence==3)Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((0,0)));
            }
            var cleared=owner.Snapshot.Get<LocalDungeonState>()!;var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(cleared.ClearedRooms.Contains((0,0)));Check.True(!cleared.DungeonCleared);Check.True(!cleared.DeadActors.Contains((ushort)(first+2)));
            Check.Equal(1U,account.Selected!.Gameplay.Quests.Active[3232].Remaining[0]);
            Check.Equal(f.Account.Selected!.Gameplay.Progression.Experience,account.Selected.Gameplay.Progression.Experience);
            var assets=await (await f.ColdStoreAsync()).ReadAssetsAsync(account,default);
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(account,assets,cleared,room,first).ScriptedRemoval);
            Check.True(assets.Receipts.Values.All(r=>r.Grants.IsEmpty));
            var move=new byte[100];move[0]=1;await LocalEntryTests.Send(client,45,move,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,29,sequence);await LocalEntryTests.ReadExpected(client,0,36,sequence);
            Check.Equal((byte)1,owner.Snapshot.Get<LocalDungeonState>()!.Room!.X);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join("\n",sink.Traces.Where(t=>t.Outcome.Contains("Reject",StringComparison.Ordinal)).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
