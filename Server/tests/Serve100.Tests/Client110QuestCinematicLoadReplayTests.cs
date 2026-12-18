using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestCinematicLoadReplayTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Oculus quest 21084 old C37 cannot acknowledge its next cinematic scene", OculusLoadReplay);
        yield return ("110CN Oculus C72 rolls back a retreat without confirming the loading scene", OculusRetreat);
    }

    private static LocalDungeonDefinition OculusDefinition()
    {
        string hash = new('A', 64);
        var middle = new LocalDungeonRoom(0, 0, 100008528,
            [new(101, 1, 0, false), new(102, 1, 0, false), new(103, 1, 0, false)], 0);
        var terminal = new LocalDungeonRoom(0, 0, 100008529,
            [new(104, 1, 0, false), new(75099, 1, 3) { Dummy = true }], 0)
        {
            CinematicDestroys = [new(1, 14883, null, hash)]
        };
        var room = new LocalDungeonRoom(0, 0, 100008522, [new(100, 1, 0, false)], 0)
        {
            CinematicEntry = new(100008528, 14881, hash), CinematicInterlude = middle, CinematicLayer = terminal
        };
        return new LocalDungeonDefinition(100000006, 1, 5, 0, 0, room)
        {
            Rooms = [room], ResourceHash = hash, QuestConnections = [21084], Client110RelaxedStory = true
        };
    }

    private static async Task OculusLoadReplay()
    {
        var definition = OculusDefinition();
        var room = definition.Start;
        var middle = room.CinematicInterlude!;
        var terminal = room.CinematicLayer!;
        var bootstrap = new Bootstrap();
        await using var session = new GameSession(16, bootstrap);
        await using var fixture = await QuestCinematicTests.Fixture.Create("client110-oculus-load-replay", owner: session.Id);
        bootstrap.Navigation = new LocalDungeonExecutor(fixture.EntryStore, null!, null!, new FoundationExecutor());
        var run = new LocalDungeonState(session.Id, fixture.Account.Epoch, fixture.Account.Selected!.Id,
            LocalDungeonPhase.Ready, 185, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, Visited = [(0, 0)], InitializedRooms = [(0, 0)]
        };
        await session.SubmitAsync(new Seed([fixture.Account, fixture.Assets, run]));

        var route = Client110DungeonModule.CommandRoutes().Single(row => row.Key.Opcode == 37).Value;
        List<WirePacket> sent = [];
        var context = new RouteContext(session, (frame, _) =>
        {
            sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

        async Task Move(ushort sequence)
        {
            var result = await session.SubmitAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = sequence });
            Check.Equal(LocalDungeonStatus.RoomStarted, ((LocalDungeonOutcome)result.Outcome!).Result);
        }

        LocalDungeonState Current() => session.Snapshot.Get<LocalDungeonState>()!;
        WirePacket Load(ushort sequence) => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 37, sequence, new byte[8]),
            TransportKind.Game, PacketDirection.ClientToServer);

        await Move(2);
        await route.HandleAsync(Load(3), context with { NativeRequestIsNew = true, NativeRequestPosition = 3 }, default);
        Check.Equal(LocalDungeonPhase.Ready, Current().Phase);
        Check.Equal(middle.MapId, Current().Scene!.MapId);

        await Move(4);
        Check.Equal(terminal.MapId, Current().Scene!.MapId);
        sent.Clear();
        await route.HandleAsync(Load(3), context with { NativeRequestIsNew = false, NativeRequestPosition = 3 }, default);
        Check.Equal(LocalDungeonPhase.Loading, Current().Phase);
        Check.True(Current().InitializedLayers.IsEmpty);
        Check.True(sent.All(packet => packet.Class == 1 && packet.Opcode == 37));

        await route.HandleAsync(Load(6), context with { NativeRequestIsNew = false, NativeRequestPosition = -1 }, default);
        Check.Equal(LocalDungeonPhase.Ready, Current().Phase);
        Check.True(Current().InitializedLayers.Contains((0, 0)));
    }

    private static async Task OculusRetreat()
    {
        var definition = OculusDefinition();
        var bootstrap = new Bootstrap { RollbackReturn = true };
        await using var session = new GameSession(16, bootstrap);
        await using var fixture = await QuestCinematicTests.Fixture.Create("client110-oculus-retreat", owner: session.Id);
        var revival = new LocalRevivalExecutor(fixture.AssetsStore, new FoundationExecutor());
        bootstrap.Navigation = new LocalDungeonExecutor(fixture.EntryStore, null!, null!, revival);
        var run = new LocalDungeonState(session.Id, fixture.Account.Epoch, fixture.Account.Selected!.Id,
            LocalDungeonPhase.Loading, 185, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = definition.Start, ActorFirst = 402, Visited = [(0, 0)],
            InitializedRooms = [(0, 0)], InCinematicLayer = true
        };
        await session.SubmitAsync(new Seed([fixture.Account, fixture.Assets, run]));

        var route = Client110DungeonModule.CommandRoutes().Single(row => row.Key.Opcode == 72).Value;
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask,
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        WirePacket Retreat(ushort sequence) => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, 72, sequence, [1, 2, 0]),
            TransportKind.Game, PacketDirection.ClientToServer);

        string before = await fixture.ReadFactsAsync();
        var failure = await route.HandleAsync(Retreat(1), context, default);
        Check.Equal("LocalDungeonSettlementRejected", failure.Outcome);
        Check.Equal(LocalDungeonPhase.Loading, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(session.Snapshot.Get<LocalDungeonState>()!.InitializedLayers.IsEmpty);
        Check.Equal(before, await fixture.ReadFactsAsync());

        bootstrap.RollbackReturn = false;
        var success = await route.HandleAsync(Retreat(2), context, default);
        Check.Equal("LocalRevivalReturned", success.Outcome);
        Check.Equal(LocalDungeonState.Empty, session.Snapshot.Get<LocalDungeonState>()!);
        Check.True(session.Snapshot.Get<LocalTownRecovery>() is { CommittedDungeonReturn: true });
    }

    private sealed record Seed(ImmutableArray<IModuleState> StateChanges) : SessionCommand, IModuleOutcome
    {
        public string Status => "Seed";
    }

    private sealed class Bootstrap : ICommandExecutor
    {
        public ICommandExecutor Navigation { get; set; } = null!;
        public bool RollbackReturn { get; set; }

        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is Seed seed)
                return new(seed.Status, seed);
            var result = await Navigation.ExecuteAsync(command, context, token);
            if (!RollbackReturn || command is not LocalDungeonReturnCommand)
                return result;
            using var prepared = result.Prepared;
            Check.True(prepared?.Success.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned });
            return new("RetreatRolledBack", new LocalRevivalOutcome(LocalRevivalStatus.Rejected,
                context.Snapshot.Get<LocalAccountSnapshot>()!, context.Snapshot.Get<LocalAssetsSnapshot>(),
                context.Snapshot.Get<LocalDungeonState>()!));
        }
    }
}
