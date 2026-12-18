using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110RaidFlowBattleTests
{
    public static IEnumerable<(string, Func<Task>)> Cases() => Client110BakalRaidTests.DirectMoveRaceCases();
}

public static partial class Client110BakalRaidTests
{
    internal static IEnumerable<(string, Func<Task>)> DirectMoveRaceCases()
    {
        yield return ("Bakal C2061 reserves an exclusive node before dungeon admission", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.Overlap));
        yield return ("Bakal C2061 releases a reservation when admission fails", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.AdmissionRejected));
        yield return ("Bakal C2061 keeps the reservation until a canceled admission finishes", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.AdmissionCanceled));
        yield return ("Bakal C2061 rejects admission from a changed party", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.PartyChanged));
        yield return ("Bakal C2061 rejects admission from an ended raid", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.RaidEnded));
        yield return ("Bakal C2061 allows concurrent passage through a cleared gatekeeper room", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.SafeHub));
        yield return ("Bakal C2061 leaving the palace applies the party retry cooldown", () => RunDirectMoveRaceAsync(DirectMoveRaceScenario.PalaceRetreat));
    }

    private enum DirectMoveRaceScenario { Overlap, AdmissionRejected, AdmissionCanceled, PartyChanged, RaidEnded, SafeHub, PalaceRetreat }

    private static async Task RunDirectMoveRaceAsync(DirectMoveRaceScenario scenario)
    {
        bool safeHub = scenario == DirectMoveRaceScenario.SafeHub;
        uint dungeonId = safeHub ? 100003154u : 100003153u;
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var templates = new BakalRewardTemplates();
        foreach (uint id in Client110BakalRaidModule.DefaultRewardPool)
            templates.Add(new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, 0xFFFF, SampleHash));
        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            Clock: clock,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            AuctionBidSeconds: 10,
            AuctionBreakSeconds: 5,
            MiniBossRespawnSeconds: 300,
            GatekeeperRespawnSeconds: 870,
            EnableAngerAndTimeoutFailure: true,
            MinimalDungeonClearCount: 0,
            EnableLastBlowTransition: false);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var towns = new BakalCampTownRoutes();
        var quests = new EmptyQuestCatalog();

        var mob = new LocalDungeonMonster(109015360u, 140, Type: 0, BlocksRoom: true);
        var boss = new LocalDungeonMonster(109014474u, 140, Type: 3, BlocksRoom: true);
        var entrance = new LocalDungeonRoom(0, 0, safeHub ? 100007464u : 100007460u, safeHub ? [] : [mob], Gates: 1);
        var bossRoom = new LocalDungeonRoom(1, 0, safeHub ? 100007465u : 100007461u, [boss], Gates: 4);
        var dungeon = new LocalDungeonDefinition(dungeonId, 1, 0, 1, 0, safeHub ? bossRoom : entrance)
        {
            Rooms = [entrance, bossRoom], BasisLevel = 140, ResourceHash = SampleHash, SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0, RoomFatigueCost = 0, DisableDrops = true, DisableClearReward = true,
            DisableExperience = true, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        const uint palaceId = 100003149;
        var throne = new LocalDungeonRoom(1, 1, 100007434u,
            [new LocalDungeonMonster(109014482u, 140, Type: 3, BlocksRoom: true)], Gates: 0);
        var palace = dungeon with { Id = palaceId, BossX = 1, BossY = 1, Start = throne, Rooms = [throne] };
        var dungeons = new MultiBakalDungeonCatalog([dungeon, palace]);
        const string sampleChannelScript =
            "[server]\n0\n"
            + "19 `普通频道` 22 `[elven_guard]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "501 `自由决斗场` 13 `[pvp]` 0 0 0 0 0 1 100 0 0 0 0 ``\n"
            + "252 `排位决斗场` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n"
            + "[/server]\n";
        var catalog = LocalChannelCatalog.Parse(sampleChannelScript, includeSpecialLobbies: true, includeRaids: true, includeClient110: true);
        var entryModule = new LocalEntryModule(new InMemoryBakalMailStore(), catalog.ChannelScriptFor(true), () => 28019, catalog);
        var baseRoutes = Client110DungeonModule.Routes(entryModule.Routes(), quests);
        baseRoutes = Client110BakalRaidModule.Routes(baseRoutes, options, coordinator);
        var routeMap = baseRoutes
            .Where(kv => kv.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261127, 10000, 8000);
        var profile = new LocalGameplayProfile([new LocalLearnedSkill(1, 1, 0)], progression, LocalQuestState.Empty, Initialized: true);

        var entryGate = new DirectMoveEntryGate(scenario == DirectMoveRaceScenario.AdmissionRejected);
        var failureAckSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFailureAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allContexts = new List<RouteContext>();
        var sessions = new List<GameSession>();
        var framesBySession = new Dictionary<Guid, List<WirePacket>>();

        async Task<RouteContext> SpawnAsync(ushort uid, string name, uint peerKey, ushort port, long gold = 500_000)
        {
            var store = new InMemoryBakalMailStore();
            ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), towns, quests);
            chain = new LocalAssetsExecutor(store, chain, templates);
            chain = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, chain);
            chain = new LocalMailboxPresentationExecutor(chain);
            chain = new LocalDungeonExecutor(store, towns, dungeons, chain, store, quests, clientDelegatedCombat: true);
            chain = new LocalDungeonCombatExecutor(store, quests, new SyntheticProgressionCatalog(), new FixedExpCatalog(), chain, enabled: true);
            chain = new LocalRevivalExecutor(store, chain);
            chain = new LocalDungeonSettlementExecutor(store, store, chain);
            if (uid == 3103)
                chain = new PausedBakalEntryExecutor(chain, entryGate);
            chain = new SeedChainExecutor(chain);

            var session = new GameSession(65, chain);
            sessions.Add(session);
            var list = new List<WirePacket>();
            framesBySession[session.Id] = list;

            var ch = new LocalCharacter(uid, 0, name, 0, 110, 1700000000, 1, stats, 152, 1, 500, 220, 0, 0, SampleHash) { Gameplay = profile };
            var assets = new LocalAssetsSnapshot(session.Id, 1, ch.Id, ch.Revision, []) { Gold = gold, Coin = 10 };
            var account = new LocalAccountSnapshot($"cloud:{uid}", session.Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var chan = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(152, 1, 500, 220, 0))
            {
                SpecialChannelId = Client110BakalRaidPackets.ChannelId,
                PendingPlacement = false
            };
            var peerState = new LocalPartyPeerState(account.OwnerGuid, account.Epoch,
                new LocalPartyPeerEndpoint(0x0100007Fu, 0x0100007Fu, port, 1, 1400), 1);
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedStateCommand(account, assets, chan, peerState));

            var ctx = new RouteContext(
                session,
                (raw, _) =>
                {
                    var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    list.Add(frame);
                    if (entryGate.Reject && uid == 3103 && frame is { Class: 1, Opcode: 2061, Sequence: 10 })
                    {
                        failureAckSent.TrySetResult();
                        return new ValueTask(releaseFailureAck.Task);
                    }
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = account.Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                NativePeerKey = peerKey,
                OnlinePeers = () => allContexts,
                FindOnlinePeer = id => allContexts.FirstOrDefault(c => c.Session.Id == id),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in batch)
                        list.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            allContexts.Add(ctx);
            return ctx;
        }

        async Task<RouteResult> DispatchAsync(RouteContext ctx, ushort opcode, byte[] body, ushort seq, CancellationToken token = default)
            => await routeMap[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []),
                ctx, token);

        static byte[] Assign(ushort uid, byte party) => new PacketWriter(12).U32(0).U32(uid).U32(party).Bytes();
        static byte[] Move(uint dungeonId) => new PacketWriter(45).Raw(new byte[13]).U32(dungeonId).U32(0)
            .I32(-1).I32(-1).U32(0).U32(0).U32(0).U32(0).Bytes();
        byte[] Ack(RouteContext ctx, ushort sequence) => framesBySession[ctx.Session.Id]
            .Single(f => f is { Class: 1, Opcode: 2061 } && f.Sequence == sequence).Body;

        try
        {
            var red = await SpawnAsync(3101, "RedLead", 2001, 16001);
            var yellow = await SpawnAsync(3103, "YelLead", 2003, 16003);
            await DispatchAsync(red, 656, BuildC656(8, "EntryReservation"), 1);
            await DispatchAsync(yellow, 10, new PacketWriter(15).U16(3101).U8(10).U32(55000).U32(1).U32(0).Bytes(), 2);
            await DispatchAsync(red, 11, new PacketWriter(7).U16(3103).U8(10).U32(0).Bytes(), 3);
            await DispatchAsync(red, 661, Assign(3101, 1), 4);
            await DispatchAsync(red, 661, Assign(3103, 2), 5);
            await DispatchAsync(red, 658, [], 6);

            if (scenario == DirectMoveRaceScenario.PalaceRetreat)
            {
                await DispatchAsync(red, 2061, Move(palaceId), 7);
                Check.Equal((byte)1, Ack(red, 7)[0]);
                await DispatchAsync(red, 37, new byte[8], 8);
                await DispatchAsync(red, 2061, Move(dungeonId), 9);
                Check.Equal((byte)1, Ack(red, 9)[0]);
                await DispatchAsync(red, 37, new byte[8], 10);
                clock.AdvanceSeconds(299);
                await DispatchAsync(red, 2061, Move(palaceId), 11);
                Check.Equal((byte)0, Ack(red, 11)[0]);
                Check.Equal((byte)9, Ack(red, 11)[1]);
                clock.AdvanceSeconds(1);
                await DispatchAsync(red, 2061, Move(palaceId), 12);
                Check.Equal((byte)1, Ack(red, 12)[0]);
                return;
            }

            if (safeHub)
                Check.True(await coordinator.CommitDungeonClearAsync(red, dungeonId, 7, CancellationToken.None));

            using var cancelAdmission = new CancellationTokenSource();
            var first = DispatchAsync(yellow, 2061, Move(dungeonId), 10, cancelAdmission.Token);
            try
            {
                await entryGate.Arrived.Task.WaitAsync(timeout);
                if (scenario == DirectMoveRaceScenario.AdmissionCanceled)
                    cancelAdmission.Cancel();

                if (scenario == DirectMoveRaceScenario.PartyChanged)
                {
                    await DispatchAsync(red, 661, Assign(3103, 3), 11).WaitAsync(timeout);
                }
                else if (scenario == DirectMoveRaceScenario.RaidEnded)
                {
                    Check.True(await coordinator.CommitDungeonClearAsync(red, 100003149, 11, CancellationToken.None)
                        .AsTask().WaitAsync(timeout));
                }
                else if (safeHub)
                {
                    await DispatchAsync(red, 2061, Move(dungeonId), 12).WaitAsync(timeout);
                    Check.Equal((byte)1, Ack(red, 12)[0]);
                    Check.True(red.Session.Snapshot.Get<LocalDungeonState>()?.Room is { X: 0, Y: 0 });
                }
                else
                {
                    await DispatchAsync(red, 2061, Move(dungeonId), 12).WaitAsync(timeout);
                    Check.Equal((byte)0, Ack(red, 12)[0]);
                    Check.Equal((byte)7, Ack(red, 12)[1]);
                    if (red.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id == dungeonId)
                        throw new InvalidOperationException("A rejected party joined the occupied combat node.");

                    if (entryGate.Reject)
                    {
                        entryGate.Resume.TrySetResult();
                        await failureAckSent.Task.WaitAsync(timeout);
                        await DispatchAsync(red, 2061, Move(dungeonId), 13).WaitAsync(timeout);
                        Check.Equal((byte)1, Ack(red, 13)[0]);
                    }
                }
            }
            finally
            {
                entryGate.Resume.TrySetResult();
                releaseFailureAck.TrySetResult();
                if (scenario == DirectMoveRaceScenario.AdmissionCanceled)
                {
                    try
                    {
                        await first.WaitAsync(timeout);
                        throw new InvalidOperationException("The canceled admission completed successfully.");
                    }
                    catch (OperationCanceledException)
                    {
                        Check.True(cancelAdmission.IsCancellationRequested);
                    }
                }
                else
                {
                    await first.WaitAsync(timeout);
                }
            }

            if (scenario == DirectMoveRaceScenario.Overlap || safeHub)
            {
                Check.Equal((byte)1, Ack(yellow, 10)[0]);
                var yellowRun = yellow.Session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(dungeonId, yellowRun.Definition!.Id);
                if (safeHub)
                    Check.True(yellowRun.Room is { X: 0, Y: 0 });
                return;
            }

            if (scenario != DirectMoveRaceScenario.AdmissionCanceled)
                Check.Equal((byte)0, Ack(yellow, 10)[0]);
            else
                Check.True(!framesBySession[yellow.Session.Id].Any(f => f is { Class: 1, Opcode: 2061, Sequence: 10 }));
            if (yellow.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                throw new InvalidOperationException("A stale or rejected request left an active dungeon run.");
            if (!entryGate.Reject && scenario != DirectMoveRaceScenario.RaidEnded)
            {
                await DispatchAsync(red, 2061, Move(dungeonId), 13).WaitAsync(timeout);
                Check.Equal((byte)1, Ack(red, 13)[0]);
            }
        }
        finally
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }

    private sealed class DirectMoveEntryGate(bool reject)
    {
        public TaskCompletionSource Arrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Reject { get; } = reject;
    }

    private sealed class PausedBakalEntryExecutor(ICommandExecutor inner, DirectMoveEntryGate gate) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalDungeonEnterCommand && gate.Arrived.TrySetResult())
            {
                await gate.Resume.Task.WaitAsync(token);
                if (gate.Reject)
                    return new CommandEffect("AdmissionRejected");
            }

            return await inner.ExecuteAsync(command, context, token);
        }
    }
}
