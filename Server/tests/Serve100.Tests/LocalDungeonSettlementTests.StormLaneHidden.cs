using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> HiddenStormFixture(string name,Guid? owner=null)
    {
        var f=await StormFixture(name,owner);
        try
        {
            f.Run=f.Run with {Permissions=LocalStormLaneRules.HiddenIds};
            var enter=new LocalDungeonEnterCommand(100000139,true,0){Difficulty=4};
            Check.Equal(LocalDungeonStatus.EntryStarted,(await StormExecute(f,enter)).Result);
            Check.True(LocalStormLaneRules.Hidden(f.Run.Definition!.Id));
            Guid run=f.Run.RunId;long revision=f.Account.Selected!.Revision;
            Check.Equal(LocalDungeonStatus.EntryReplay,(await StormExecute(f,enter)).Result);
            Check.Equal(run,f.Run.RunId);Check.Equal(revision,f.Account.Selected.Revision);
            await StormExecute(f,new LocalDungeonLoadedCommand());await Kill(f,402);
            await StormExecute(f,new LocalDungeonMoveCommand(1,0));await StormExecute(f,new LocalDungeonLoadedCommand());await Kill(f,403);
            await StormExecute(f,new LocalDungeonMoveCommand(2,0));await StormExecute(f,new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(405,f.Account.Selected.Id))).Result);
            Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(405,ushort.MaxValue))).Outcome!).Result);
            await Kill(f,404);
            Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(405,ushort.MaxValue))).Outcome!).Result);
            await StormExecute(f,new LocalDungeonMoveCommand(3,0));await StormExecute(f,new LocalDungeonLoadedCommand());
            Check.Equal(100000218U,f.Run.Room!.MapId);Check.True(!f.Run.DungeonCleared);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    internal static async Task StormLaneHiddenTransactions()
    {
        await using var f=await HiddenStormFixture("storm-hidden-transactions");
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Confirmation(412,f.Account.Selected!.Id))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,new LocalDungeonMoveCommand(4,0))).Result);
        CombatRejected(await Combat(f,Death(412,ushort.MaxValue)),"Prion itself cannot consume arrival cleanup");
        long revision=f.Account.Selected.Revision;
        await Sql(f,"CREATE TRIGGER abort_prion_arrival BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Prion arrival rollback'");
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(406,ushort.MaxValue))).Outcome!).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(!f.Run.DeadActors.Contains(406));
        await Sql(f,"DROP TRIGGER abort_prion_arrival");
        for(ushort actor=406;actor<412;actor++)
        {
            var removed=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,removed.Result);Check.Equal(LocalStormLaneRules.ArrivalVersion,removed.ProvenanceVersion);
            Check.Equal(0U,removed.ExperienceAward);Check.True(removed.Drops.IsEmpty);Check.True(!f.Run.DungeonCleared);
            revision=f.Account.Selected.Revision;
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(actor,ushort.MaxValue))).Outcome!).Result);
            Check.Equal(revision,f.Account.Selected.Revision);
            CombatRejected(await Combat(f,Death(actor,ushort.MaxValue,1)),"Changed arrival cleanup input");
        }
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,406);var receipt=f.Assets.Receipts[key];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        Check.True(input.StormCleanup!.Arrival);Check.True(input.StormCleanup.Prerequisites.IsEmpty);
        var corrupt=f.Assets with {Receipts=f.Assets.Receipts.SetItem(key,receipt with
            {Input=JsonSerializer.Serialize(input with {StormCleanup=input.StormCleanup with {Arrival=false}})})};
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,corrupt,f.Run,f.Run.Room!,406));
        await Kill(f,412);Check.True(f.Run.DungeonCleared);Check.True(f.Run.ClearedRooms.Contains((3,0)));
        Check.True(!f.Run.Visited.Contains((4,0))&&!f.Run.Visited.Contains((5,0)));
        // The native boss is in room four. Empty tail maps neither gate clear
        // nor reopen a completed run's combat or settlement.
        Check.Equal(LocalDungeonStatus.Rejected,(await StormExecute(f,new LocalDungeonMoveCommand(4,0))).Result);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        for(ushort actor=406;actor<412;actor++)
            Check.True(LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,actor).ScriptedRemoval);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(412,f.Account.Selected!.Id))).Result);
        var cards=new CardRewards();Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,Free());
        long gold=f.Assets.Gold;revision=f.Account.Selected.Revision;
        await Execute(f,Free());Check.Equal(gold,f.Assets.Gold);Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(1,cards.Calls.Count);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal((ushort)148,f.Account.Selected.Gameplay.Progression.Fatigue);
    }
    internal static async Task StormLaneHiddenTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await HiddenStormFixture("storm-hidden-tcp",owner.Id);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests));
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new StormTowns(),StormLaneTests.Catalog(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store,f.Quests,true),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort seq=1;
            for(ushort actor=406;actor<412;actor++)
            {
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),seq);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,seq++)).Body);
            }
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            Check.True(!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared);
            await LocalEntryTests.Send(client,39,Death(412,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
            await LocalEntryTests.ReadExpected(client,0,38,seq);await LocalEntryTests.ReadExpected(client,0,37,seq++);
            await LocalEntryTests.Send(client,117,Confirmation(412,f.Account.Selected.Id).CompleteBody.ToArray(),seq);
            Check.Bytes([1,1,156,1],(await LocalEntryTests.ReadExpected(client,0,115,seq)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,seq++)).Body);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
            foreach(ushort opcode in new ushort[]{34,37,35,36})await LocalEntryTests.ReadExpected(client,0,opcode,seq);seq++;
            await LocalEntryTests.Send(client,69,[],seq);await LocalEntryTests.ReadExpected(client,1,69,seq++);
            await LocalEntryTests.Send(client,70,[],seq);await LocalEntryTests.ReadExpected(client,1,70,seq++);
            await LocalEntryTests.Send(client,71,Free().CompleteBody.ToArray(),seq);await LocalEntryTests.ReadExpected(client,1,71,seq++);
            var cleared=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(100000218U,cleared.Room!.MapId);
            Check.True(cleared.DungeonCleared&&!cleared.Visited.Contains((4,0))&&!cleared.Visited.Contains((5,0)));
            await LocalEntryTests.Send(client,72,[1,2,0],seq);
            Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(client,1,72,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq++);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(account));
            var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(owner.Id,account.Epoch,deadline.Token);
            var assets=await cold.ReadAssetsAsync(saved,deadline.Token);
            Check.Equal((ushort)148,saved.Selected!.Gameplay.Progression.Fatigue);
            Check.True(assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(cleared)));
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
