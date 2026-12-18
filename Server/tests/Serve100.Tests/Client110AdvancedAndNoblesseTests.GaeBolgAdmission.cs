using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task GaeBolgDirectMovePreservesFloorOnRejectedAdmission()
    {
        var catalog = new GaeBolgAdmissionCatalog();
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var executor = new GaeBolgAdmissionExecutor(store, catalog);
        await using var session = new GameSession(32, executor);
        var character = MakeTestCharacter(110, 170, 2);
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1,
            LocalEntryPhase.Selected, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, account.Epoch, character.Id, character.Revision, []);
        store.Accounts[account.Account] = new(account, assets);
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new(170, 2, 600, 200, 0)) { SpecialChannelId = 88 };
        var floor = new LocalDungeonRoom(2, 0, 100008831, []);
        var definition = new LocalDungeonDefinition(100003322, 110, 0, 2, 0, floor) { Rooms = [floor] };
        var ground = new LocalDungeonGroundDrop(1, 2, 0, 402, character.Id, "fixture", new(1));
        var prior = new LocalDungeonState(session.Id, 1, character.Id, LocalDungeonPhase.Ready, 355,
            [100003322u, 100003323u, 100003324u, 100003325u], definition)
        {
            RunId = Guid.NewGuid(),
            Room = floor,
            DungeonCleared = true,
            Client110SpecialLobbyEntry = true,
            GroundDrops = ImmutableDictionary<uint, LocalDungeonGroundDrop>.Empty.Add(ground.ObjectKey, ground),
            NextGroundSlot = 2
        };
        await session.SubmitAsync(new SeedStateCommand(account, channel, assets, prior));

        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { ChannelId = 88, Client110Bridge = true };
        var routes = Client110AdvancedDungeonModule.Routes(
            Array.Empty<KeyValuePair<RouteKey, IFrameHandler>>(),
            () => new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)).ToDictionary();
        var harness = new Harness(session, context, routes, sent);
        static byte[] Move(uint target) => new PacketWriter(45).Raw(Garbage13(0xB7)).U32(target).U32(3).Raw(new byte[24]).Bytes();

        byte[] inspect = new PacketWriter(21).Raw(Garbage13(0xB8)).U32(4).I32(-1).Bytes();
        await harness.SendAsync(2098, inspect);
        var original = sent.Last(packet => packet is { Class: 0, Opcode: 2361 }).Body;
        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003323));
        RequireRejected(sent);
        Check.True(ReferenceEquals(prior, session.Snapshot.Get<LocalDungeonState>()),
            "Rejected target resources must preserve the exact active floor, including unclaimed ground drops");

        sent.Clear();
        await harness.SendAsync(2098, inspect);
        var retained = sent.Last(packet => packet is { Class: 0, Opcode: 2361 }).Body;
        Check.True(original.SequenceEqual(retained), "Rejected admission must preserve stage, score and security devices");

        catalog.TargetAvailable = true;
        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003324));
        RequireRejected(sent);

        var uncleared = prior with { DungeonCleared = false };
        await session.SubmitAsync(new SeedStateCommand(uncleared));
        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003323));
        RequireRejected(sent);
        var offElevator = prior with { Room = floor with { MapId = 100008830 } };
        await session.SubmitAsync(new SeedStateCommand(offElevator));
        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003323));
        RequireRejected(sent);

        await session.SubmitAsync(new SeedStateCommand(prior));
        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003323));
        Check.True(sent[0] is { Class: 1, Opcode: 2061, Body: [1] });
        var advanced = sent.Single(packet => packet is { Class: 0, Opcode: 2361 }).Body;
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(advanced));
        var next = session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(next is { Definition.Id: 100003323, Room.MapId: 100008832, Phase: LocalDungeonPhase.Loading }
            && next.RunId != prior.RunId && next.GroundDrops.IsEmpty && next.NextGroundSlot == 1,
            "Successful admission creates a clean destination run at the native start");

        sent.Clear();
        await harness.SendAsync(Client110BakalRaidPackets.DungeonDirectMoveOpcode, Move(100003323));
        RequireRejected(sent);
        Check.True(ReferenceEquals(next, session.Snapshot.Get<LocalDungeonState>()), "Replay must preserve the new run");

        static void RequireRejected(List<WirePacket> packets)
        {
            Check.True(packets is [{ Class: 1, Opcode: 2061, Body: [0, 4, 0] }],
                "Rejected elevator admission must send only ACK2061 failure");
        }
    }

    private sealed class GaeBolgAdmissionExecutor(LocalPartyDungeonCoordinatorTests.MemoryStore store,
        GaeBolgAdmissionCatalog catalog) : ICommandExecutor
    {
        private readonly LocalDungeonExecutor _dungeon = new(store, new GaeBolgAdmissionTown(), catalog, new SeedExecutor());

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => _dungeon.ExecuteAsync(command, context, token);
    }

    private sealed class GaeBolgAdmissionCatalog : ILocalDungeonCatalog
    {
        public bool TargetAvailable { get; set; }
        public ushort? RejectCharacter { get; set; }
        public ImmutableArray<uint> Available(int gate, byte level) => gate == 355 ? [100003322, 100003323, 100003324, 100003325] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
        {
            if (gate != 355 || id is < 100003322 or > 100003325 || id is (100003323 or 100003325) && !TargetAvailable)
                return null;
            uint map = id switch
            {
                100003322 => 100008831,
                100003323 => 100008832,
                100003324 => 100008837,
                _ => 100008838
            };
            var start = new LocalDungeonRoom(0, 0, map, []);
            return new(id, 110, 0, 0, 0, start)
            {
                Difficulty = 3,
                Rooms = [start],
                UsesOrdinaryRewards = true,
                MaximumPartyMembers = 4
            };
        }

        public LocalDungeonDefinition? GetForCharacter(int gate, uint id, LocalCharacter character, uint questHint,
            ImmutableArray<ushort> eligibleQuests, byte difficulty)
            => id is (100003323 or 100003325) && RejectCharacter == character.Id ? null
                : Get(gate, id, character.Level) is { } definition
                    ? definition with { Difficulty = difficulty, MazeIndex = (byte)(id == 100003325 && difficulty >= 3 ? 1 : 0) }
                    : null;
    }

    private static async Task GaeBolgSharedElevatorCommitsAllMembersTogether()
    {
        await using var world = new LocalPartyWorld();
        await using var leader = new GameSession(32, new SeedExecutor());
        await using var follower = new GameSession(32, new SeedExecutor());
        var catalog = new GaeBolgAdmissionCatalog { TargetAvailable = true };
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var coordinator = new LocalPartyDungeonCoordinator(world, store, store, store, new GaeBolgAdmissionTown(),
            catalog, peerReady: _ => true, seedSource: () => 413);
        await using var dungeonHost = new LocalPartyDungeonHost(world, coordinator);
        var partyHost = new LocalPartyModule(world, dungeonHost);
        GameSession[] sessions = [leader, follower];
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new(170, 2, 600, 200, 0)) { SpecialChannelId = 88 };
        for (int index = 0; index < sessions.Length; index++)
        {
            var session = sessions[index];
            ushort id = (ushort)(8100 + index);
            var character = WithFame(MakeTestCharacter(110, 170, 2, id, $"GaeBolg{id}"), 48000);
            var account = new LocalAccountSnapshot($"cloud:{id}", session.Id, 1,
                LocalEntryPhase.Selected, [character], character);
            var assets = new LocalAssetsSnapshot(session.Id, account.Epoch, id, character.Revision, []);
            store.Accounts[account.Account] = new(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, channel, assets));
        }

        var leaderId = LocalPartyIdentity.Capture(leader, 88)!;
        var followerId = LocalPartyIdentity.Capture(follower, 88)!;
        Check.True(leaderId is not null && followerId is not null, "The ch88 lobby must publish both party identities");
        Check.True((await world.SetAsync(leaderId!, LocalPartyPreferences.Default)).Accepted);
        Check.True((await world.InviteAsync(leaderId!, followerId!, 0)).Accepted);
        Check.True((await world.AnswerAsync(followerId!, leaderId!.Character, true)).Accepted);
        List<WirePacket>[] sent = [[], []];
        RouteContext[] peers = [];
        var fallback = new DelegateHandler((_, _) => throw new InvalidOperationException("The shared request reached a solo route"));
        var routes = Client110AdvancedDungeonModule.Routes(new ushort[] { 15, 16 }
            .Select(opcode => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), fallback)),
            () => new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), parties: world, partyDungeons: coordinator).ToDictionary();
        peers = sessions.Select((session, index) => new RouteContext(session, (raw, _) =>
        {
            sent[index].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 88, Client110Bridge = true, OnlinePeers = () => peers,
            FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
            TrySendBatch = (frames, guard) =>
            {
                if (!guard())
                    return false;
                sent[index].AddRange(frames.Select(frame => PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)));
                return true;
            }
        }).ToArray();

        ushort sequence = 1;
        async ValueTask<RouteResult> Dispatch(ushort opcode, byte[] body)
        {
            var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, sequence++, false, body, []);
            return await partyHost.HandleAsync(request, routes[new(request.Transport, request.Direction, request.Class, opcode)],
                peers[0], CancellationToken.None);
        }
        static byte[] Enter(uint dungeon, byte difficulty) => new PacketWriter(21).U32(dungeon).U8(difficulty).Raw(new byte[16]).Bytes();
        await Dispatch(2097, []);
        foreach (var frames in sent)
            frames.Clear();
        await Dispatch(15, new PacketWriter(4).U32(100003324).Bytes());
        await Dispatch(16, Enter(100003324, 2));
        var admitted = coordinator.For(leaderId!)!;
        Check.True(admitted.Run.Definition?.Id == 100003324
            && sent.All(frames => frames.Any(packet => packet is { Class: 0, Opcode: 2361 })),
            "The real party router must commit C16 and run the advanced HUD publication");
        var oldRoom = admitted.Run.Definition!.Start;
        var ground = new LocalDungeonGroundDrop(1, oldRoom.X, oldRoom.Y, 402, leaderId!.Character, "fixture", new(1));
        var cleared = admitted.Run with
        {
            Phase = LocalDungeonPhase.Ready,
            DungeonCleared = true,
            ClearedRooms = admitted.Run.ClearedRooms.Add((oldRoom.X, oldRoom.Y)),
            GroundDrops = admitted.Run.GroundDrops.Add(ground.ObjectKey, ground)
        };
        var priorParty = admitted with { Run = cleared, Loaded = sessions.Select(s => s.Id).ToImmutableHashSet() };
        var reservations = new List<SessionReservation>();
        try
        {
            foreach (var owner in sessions.Append(world.Owner).OrderBy(s => s.Id))
                reservations.Add(await owner.ReserveAsync());
            var effects = reservations.Select(reservation =>
            {
                var snapshot = reservation.Snapshot;
                IModuleState state = reservation.Session == world.Owner
                    ? snapshot.Get<LocalPartyDungeonWorldState>()! with
                    {
                        Cohorts = snapshot.Get<LocalPartyDungeonWorldState>()!.Cohorts.SetItem(priorParty.Roster.Generation, priorParty)
                    }
                    : snapshot.Get<LocalDungeonState>()! with
                    {
                        Phase = cleared.Phase,
                        DungeonCleared = cleared.DungeonCleared,
                        ClearedRooms = cleared.ClearedRooms,
                        GroundDrops = cleared.GroundDrops
                    };
                return new CommandEffect("TestClearedElevator", new LocalPartyDungeonPublication([state]));
            }).ToArray();
            SessionCoordination.Commit(reservations, effects, () => { });
        }
        finally
        {
            foreach (var reservation in reservations)
                await reservation.DisposeAsync();
        }

        foreach (var frames in sent)
            frames.Clear();
        byte[] move = new PacketWriter(45).Raw(Garbage13(0xC8)).U32(100003325).U32(2).Raw(new byte[24]).Bytes();
        var prior = sessions.Select(session => session.Snapshot.Get<LocalDungeonState>()!).ToArray();
        int writes = store.Commits;
        catalog.RejectCharacter = followerId!.Character;
        await Dispatch(2061, move);
        Check.True(sent[0] is [{ Class: 1, Opcode: 2061, Body: [0, 4, 0] }] && sent[1].Count == 0,
            "One rejected member must leave both clients on the original floor");
        Check.Equal(writes, store.Commits);
        Check.True(ReferenceEquals(priorParty, coordinator.For(leaderId))
            && sessions.Select((session, index) => ReferenceEquals(prior[index], session.Snapshot.Get<LocalDungeonState>())).All(same => same));

        catalog.RejectCharacter = null;
        sent[0].Clear();
        await Dispatch(2061, move);
        Check.True(sent[0][0] is { Class: 1, Opcode: 2061, Body: [1] });
        Check.Equal(writes + 1, store.Commits);
        var destination = coordinator.For(leaderId)!.Run;
        Check.True(destination is { Definition: { Id: 100003325, MazeIndex: 1, Difficulty: 3 }, Phase: LocalDungeonPhase.Loading }
            && destination.RunId != cleared.RunId && destination.GroundDrops.IsEmpty);
        for (int index = 0; index < sessions.Length; index++)
        {
            var run = sessions[index].Snapshot.Get<LocalDungeonState>()!;
            Check.True(run.RunId == destination.RunId && run.Seed == destination.Seed && run.ActorFirst == destination.ActorFirst);
            Check.True(sent[index].Any(packet => packet is { Class: 0, Opcode: 2361 }));
            var elevatorN29 = sent[index].Single(packet => packet is { Class: 0, Opcode: 29 });
            Check.Equal((byte)0xFF, elevatorN29.Body[^1]);
            // SendEntryAsync emits only 1 self Mode1 (never teammate PeerMode1 during in-dungeon elevator direct move).
            Check.Equal(1, sent[index].Count(packet => packet is { Class: 0, Opcode: 2 } && packet.Body.Length > 0 && packet.Body[0] == 1));
        }

        var deadlineMap = (System.Collections.IDictionary)typeof(LocalPartyDungeonHost)
            .GetField("_deadlines", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(dungeonHost)!;
        var deadline = deadlineMap[priorParty.Roster.Generation];
        Check.True(deadline?.GetType().GetProperty("Run")?.GetValue(deadline) is Guid scheduled && scheduled == destination.RunId,
            "The real party host must replace the F3 deadline with the committed F4 loading deadline before C37");

        var closed = await coordinator.CloseAsync(leader.Id);
        Check.True(closed.Accepted && sessions.All(session => session.Snapshot.Get<LocalDungeonState>()?.Phase == LocalDungeonPhase.Idle),
            "Fixture should leave both players ready for a waiting-area retry");
        foreach (var session in sessions)
            await session.SubmitAsync(new SeedStateCommand(LocalTownRecovery.Empty));
        foreach (var frames in sent)
            frames.Clear();
        await Dispatch(15, new PacketWriter(4).U32(100003322).Bytes());
        await Dispatch(16, Enter(100003322, 0));
        Check.True(coordinator.For(leaderId)?.Run is { Definition: { Id: 100003325, MazeIndex: 1, Difficulty: 3 } },
            "The native F1 request must reopen authoritative F4 Maze 1 through the real party router");
    }

    private sealed class GaeBolgAdmissionTown : ILocalTownRoutes
    {
        public int? DungeonGate(ushort town, ushort area) => town == 170 && area == 2 ? 355 : null;
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => false;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }
}

