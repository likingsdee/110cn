using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110LegionPreBakalTests
{
    public static IEnumerable<(string, Func<Task>)> RaidFlowCases()
    {
        yield return ("110CN Legion preserves next phase across party leader transfer", LegionProgressSurvivesLeaderTransfer);
        yield return ("110CN Legion rejected member rolls back entry and can retry", LegionEntryRejectionRollsBackAndCanRetry);
        yield return ("110CN Legion queue failure tears down admitted peers and can retry", LegionEntryQueueFailureRollsBack);
        yield return ("110CN Legion cancellation during member commit rolls back the late admission", LegionCancellationDuringCommitRollsBack);
        yield return ("110CN Legion uncertain member commit propagates the original error", LegionUncertainCommitPropagates);
        yield return ("110CN Legion new party starts from idle after disband", LegionDisbandDoesNotTransferProgress);
        yield return ("110CN Pre-Bakal countdown recovers when the original leader disconnects", PreBakalCountdownRecoversAfterLeaderDisconnect);
        yield return ("110CN Pre-Bakal solo can restart countdown after reconnect", PreBakalCountdownRecoversAfterSoloReconnect);
    }

    private static async Task LegionProgressSurvivesLeaderTransfer()
    {
        await using var fx = await CreateRaidFlowCloisterPartyAsync();
        const uint legionType = (uint)Client110LegionType.DimensionCloister;
        await fx.SendAsync(0, 2044, BuildC2044(legionType, 0), 30);
        await fx.SendAsync(0, 37, new byte[8], 31);
        await fx.SendAsync(1, 37, new byte[8], 32);
        var run = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        ushort actor = LocalDungeonNavigation.SceneActorBase(run);
        byte[] kill = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes)
            .U32(actor).U16(fx.Characters[0].Id).U64(0).U32(0).U64(0).U32(0).U8(0).Raw(new byte[39]).Bytes();
        fx.ClearAll();
        await fx.SendAsync(0, 39, kill, 33);
        var clearedPanel = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(clearedPanel.Body.AsSpan(0x0b, 4)));
        await fx.SendAsync(0, 2045, BuildC2045(legionType, 1, 0), 34);
        await fx.SendAsync(0, 72, [1, 2, 1], 35);
        await fx.SendAsync(1, 72, [1, 2, 1], 36);
        foreach (var session in fx.Sessions)
            await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());

        var identity = LocalPartyModule.CaptureScope(fx.Sessions[0], 84, ready: false)!;
        var roster = fx.PartyWorld.For(identity)!;
        var nextLeader = roster.Members.Single(m => m.Identity.Session == fx.Sessions[1]);
        var transfer = await fx.PartyWorld.TransferLeaderAsync(identity, roster, nextLeader);
        Check.True(transfer.Accepted, transfer.Reason ?? transfer.Status);
        fx.ClearAll();

        await fx.SendAsync(1, 35, new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes(), 37);
        var panel = fx.Sent[1].Last(f => f.Class == 0 && f.Opcode == 2322);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(panel.Body.AsSpan(0x0b, 4)));
        Check.True(fx.Sent[1].Any(f => f.Class == 1 && f.Opcode == 2079), "New leader must receive the next phase selection");
    }

    private static async Task LegionEntryRejectionRollsBackAndCanRetry()
    {
        int rejectedMember = 0;
        await using var fx = await CreateRaidFlowCloisterPartyAsync(member => member == rejectedMember);
        var body = BuildC2044((uint)Client110LegionType.DimensionCloister, 0);
        foreach (int member in new[] { 0, 1 })
        {
            rejectedMember = member;
            fx.ClearAll();
            var result = await fx.SendAsync(0, 2044, body, (ushort)(30 + member));
            Check.Equal("Client110LegionEnterRejected", result.Outcome);
            Check.Equal((byte)0, fx.Sent[0].Single(f => f.Class == 1 && f.Opcode == 2044).Body[0]);
            for (int i = 0; i < 2; i++)
            {
                Check.True(fx.Sessions[i].Snapshot.Get<LocalDungeonState>() is null or { Phase: LocalDungeonPhase.Idle });
                Check.True(fx.Sent[i].All(f => f.Class != 0 || f.Opcode is not (27 or 29 or 1474)), "Admission rejection must not publish entry frames");
            }
        }

        rejectedMember = -1;
        fx.ClearAll();
        Check.Equal("Client110LegionEnterAccepted", (await fx.SendAsync(0, 2044, body, 32)).Outcome);
        Check.Equal((byte)1, fx.Sent[0].Single(f => f.Class == 1 && f.Opcode == 2044).Body[0]);
        var leader = fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
        var follower = fx.Sessions[1].Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(LocalDungeonPhase.Loading, leader.Phase);
        Check.Equal(leader.RunId, follower.RunId);

        var competingSelection = await fx.Sessions[1].SubmitAsync(new LocalDungeonSelectCommand(follower.Definition!.Id)
        {
            DirectMoveReplaceActive = true,
            ExpectedPriorRun = LocalDungeonState.Empty
        });
        Check.True(competingSelection.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Rejected });
        Check.True(ReferenceEquals(follower, fx.Sessions[1].Snapshot.Get<LocalDungeonState>()));
    }

    private static async Task LegionEntryQueueFailureRollsBack()
    {
        bool failFollowerEntry = true;
        await using var fx = await CreateRaidFlowCloisterPartyAsync(permitBatch: (member, frames) =>
            !failFollowerEntry || member != 1 || frames.All(raw =>
                PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient).Opcode != 27));
        var body = BuildC2044((uint)Client110LegionType.DimensionCloister, 0);
        fx.ClearAll();
        Check.Equal("Client110LegionEnterRejected", (await fx.SendAsync(0, 2044, body, 30)).Outcome);
        Check.Equal((byte)0, fx.Sent[0].Single(f => f.Class == 1 && f.Opcode == 2044).Body[0]);
        Check.True(fx.Sent[1].Any(f => f.Class == 0 && f.Opcode == LocalEntryPackets.AreaOpcode));
        foreach (var session in fx.Sessions)
            Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);

        failFollowerEntry = false;
        fx.ClearAll();
        Check.Equal("Client110LegionEnterAccepted", (await fx.SendAsync(0, 2044, body, 31)).Outcome);
    }

    private static async Task LegionCancellationDuringCommitRollsBack()
    {
        var queuedCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowCommit = new ManualResetEventSlim();
        using var routeCancellation = new CancellationTokenSource();
        await using var fx = await CreateRaidFlowCloisterPartyAsync(onEntryCommit: member =>
        {
            if (member != 1)
                return;
            queuedCommit.TrySetResult();
            if (!allowCommit.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Regression fixture failed to release the committed admission");
        });
        fx.ClearAll();
        var enter = fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0),
            30, routeCancellation.Token);
        try
        {
            await queuedCommit.Task.WaitAsync(TimeSpan.FromSeconds(3));
            routeCancellation.Cancel();
            // The leader would be unwound before the follower's paused COMMIT
            // if the route stopped awaiting the transaction result on cancellation.
            var deadline = Task.Delay(200);
            while (!deadline.IsCompleted
                && fx.Sessions[0].Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading })
                await Task.WhenAny(deadline, Task.Delay(5));
        }
        finally
        {
            allowCommit.Set();
        }

        await Check.ThrowsAsync<OperationCanceledException>(() => enter);
        foreach (var session in fx.Sessions)
            Check.Equal(LocalDungeonPhase.Idle, session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[0].All(frame => frame.Class != 1 || frame.Opcode != 2044));
    }

    private static async Task LegionUncertainCommitPropagates()
    {
        var commitError = new InvalidDataException("Regression member COMMIT result unknown");
        await using var fx = await CreateRaidFlowCloisterPartyAsync(onEntryCommit: member =>
        {
            if (member == 1)
                throw commitError;
        });
        fx.ClearAll();

        try
        {
            await fx.SendAsync(0, 2044, BuildC2044((uint)Client110LegionType.DimensionCloister, 0), 30);
            throw new InvalidOperationException("Expected the original admission commit error");
        }
        catch (InvalidDataException error)
        {
            Check.True(ReferenceEquals(commitError, error));
        }

        Check.True(fx.Sessions[1].UncertainCommit is not null);
        Check.Equal(LocalDungeonPhase.Idle, fx.Sessions[0].Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(fx.Sent[0].All(frame => frame.Class != 1 || frame.Opcode != 2044));
    }

    private static async Task LegionDisbandDoesNotTransferProgress()
    {
        await using var fx = await CreateRaidFlowCloisterPartyAsync();
        var identity = LocalPartyModule.CaptureScope(fx.Sessions[0], 84, ready: false)!;
        var previous = fx.PartyWorld.For(identity)!;
        await fx.PartyWorld.CloseAsync(fx.Sessions[0].Id);
        await fx.PartyWorld.CloseAsync(fx.Sessions[1].Id);
        Check.True((await fx.PartyWorld.SetAsync(identity, previous.Settings)).Accepted);

        fx.ClearAll();
        await fx.SendAsync(0, 35, new PacketWriter(7).U16(562).U16(234).U8(5).U16(100).Bytes(), 30);
        var panel = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(panel.Body.AsSpan(3, 4)));
    }

    private static async Task PreBakalCountdownRecoversAfterLeaderDisconnect()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        var entryRoom = new LocalDungeonRoom(0, 0, 100008001u, [], 0x0F);
        uint dungeon = catalog.PreBakal.DungeonId;
        var definition = RaidFlowDefinition(dungeon, entryRoom);
        await using var fx = await MultiPlayerLegionFixture.CreateAsync(2, catalog.PreBakal.ChannelType, catalog.PreBakal.TownId, 2,
            new() { [(339, dungeon)] = definition }, [], preBakalStartCountdownMs: 160);
        await JoinRaidFlowPartyAsync(fx, 17);
        Check.Equal("Client110PreBakalStarted", (await fx.SendAsync(0, 2064, [], 20)).Outcome);
        await fx.Sessions[0].DisposeAsync();
        await fx.PartyWorld.CloseAsync(fx.Sessions[0].Id);

        var timeout = Task.Delay(TimeSpan.FromSeconds(3));
        while (fx.Sessions[1].Snapshot.Get<LocalDungeonState>() is not { Phase: LocalDungeonPhase.Loading }
            && !timeout.IsCompleted)
        {
            await Task.WhenAny(timeout, Task.Delay(20));
        }

        Check.True(fx.Sessions[1].Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading },
            "The unchanged party must finish the countdown using its new leader");
    }

    private static async Task PreBakalCountdownRecoversAfterSoloReconnect()
    {
        var catalog = Client110LegionBakalCatalog.Default;
        var route = Client110LegionPreBakalModule.Routes([], catalog, false, rewardGranter: null,
            preBakalStartCountdownMs: 100).Single(item => item.Key.Opcode == 2064).Value;
        var character = MakeTestCharacter(110, 161, 2);
        async Task<RouteContext> CreateSessionAsync(
            TaskCompletionSource? entered = null, Func<byte[], CancellationToken, ValueTask>? send = null)
        {
            var session = new GameSession(64, new SeedExecutor());
            var account = new LocalAccountSnapshot("cloud:1001", session.Id, 1,
                LocalEntryPhase.Selected, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
                Position: new LocalTownPoint(161, 2, 562, 234, 0))
            {
                SpecialChannelId = checked((ushort)catalog.PreBakal.ChannelType),
                PendingPlacement = false
            };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            return new RouteContext(session, send ?? ((_, _) => ValueTask.CompletedTask), (outcome, _) =>
            {
                if (outcome == "Client110PreBakalCountdownAutoEntered")
                    entered?.TrySetResult();
                return ValueTask.CompletedTask;
            }) { ChannelId = catalog.PreBakal.ChannelType, Client110Bridge = true };
        }

        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2064, 1, false, [], []);
        var initialAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInitialAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = await CreateSessionAsync(send: async (_, _) =>
        {
            initialAck.TrySetResult();
            await releaseInitialAck.Task;
        });
        await using var originalSession = original.Session;
        var originalStart = route.HandleAsync(packet, original, CancellationToken.None).AsTask();
        try
        {
            await initialAck.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await originalSession.DisposeAsync();

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reconnected = await CreateSessionAsync(entered);
            await using var reconnectedSession = reconnected.Session;
            Check.Equal("Client110PreBakalStarted", (await route.HandleAsync(packet, reconnected, CancellationToken.None)).Outcome);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check.Equal(LocalDungeonPhase.Loading, reconnectedSession.Snapshot.Get<LocalDungeonState>()!.Phase);
        }
        finally
        {
            releaseInitialAck.TrySetResult();
            await originalStart;
        }
    }

    private static async Task<MultiPlayerLegionFixture> CreateRaidFlowCloisterPartyAsync(
        Func<int, bool>? rejectEntry = null, Func<int, IReadOnlyList<byte[]>, bool>? permitBatch = null,
        Action<int>? onEntryCommit = null)
    {
        var catalog = Client110LegionBakalCatalog.Default;
        uint dungeon = catalog.DimensionCloister.Bosses[0].DungeonId;
        var boss = new LocalDungeonMonster(109015901u, 140, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(0, 0, 100008001u, [boss], 0x0F);
        var fx = await MultiPlayerLegionFixture.CreateAsync(2, 84, 160, 2,
            new() { [(347, dungeon)] = RaidFlowDefinition(dungeon, room) },
            catalog.DimensionCloister.OperationTiers.Select(t => t.RewardBoxItemId), rejectEntry, permitBatch: permitBatch, onEntryCommit: onEntryCommit);
        try
        {
            await JoinRaidFlowPartyAsync(fx, 18);
            await fx.SendAsync(0, 2042, BuildC2042((uint)Client110LegionType.DimensionCloister), 20);
            var panel = fx.Sent[0].Last(f => f.Class == 0 && f.Opcode == 2322);
            short card = BinaryPrimitives.ReadInt16LittleEndian(panel.Body.AsSpan(0x3f, 2));
            await fx.SendAsync(0, 2079, BuildC2046OrC2079(2, card), 21);
            return fx;
        }
        catch
        {
            await fx.DisposeAsync();
            throw;
        }
    }

    private static async Task JoinRaidFlowPartyAsync(MultiPlayerLegionFixture fx, byte semiRaidType)
    {
        Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(0, 2, BuildUdpRegister(7700), 1)).Outcome);
        Check.Equal("LocalPartyPeerRegistered", (await fx.SendAsync(1, 2, BuildUdpRegister(7701), 2)).Outcome);
        Check.Equal("LocalPartyCreated", (await fx.SendAsync(0, 12, BuildC12LegionParty(semiRaidType), 3)).Outcome);
        byte[] invite = new PacketWriter(13).U16(fx.Characters[1].Id).U8(0).U32(0x33445566u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await fx.SendAsync(0, 10, invite, 4)).Outcome);
        byte[] join = new PacketWriter(7).U16(fx.Characters[0].Id).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await fx.SendAsync(1, 11, join, 5)).Outcome);
    }

    private static LocalDungeonDefinition RaidFlowDefinition(uint dungeon, LocalDungeonRoom room)
        => new(dungeon, 1, 0, room.X, room.Y, room)
        {
            Rooms = [room],
            BasisLevel = 140,
            ResourceHash = SampleHash,
            SelectableDifficulties = [0, 1, 2, 3, 4],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0,
            DisableDrops = true,
            DisableClearReward = true,
            DisableExperience = true,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false,
            ExperienceMultiplier = 0
        };

    private sealed class LegionEntryGateExecutor(ICommandExecutor inner, Func<bool> rejects, Action? beforeCommit) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalDungeonEnterCommand && rejects())
            {
                var snapshot = context.Snapshot;
                var outcome = new LocalDungeonOutcome(LocalDungeonStatus.Rejected,
                    snapshot.Get<LocalAccountSnapshot>()!, snapshot.Get<LocalDungeonState>()!, Reason: "Regression admission refusal");
                return new CommandEffect("LocalDungeon", outcome);
            }

            var effect = await inner.ExecuteAsync(command, context, token);
            return command is LocalDungeonEnterCommand && beforeCommit is not null
                ? effect with { Prepared = new EntryCommitProbe(effect, beforeCommit) }
                : effect;
        }
    }

    private sealed class EntryCommitProbe(CommandEffect original, Action beforeCommit) : IPreparedCommandEffect
    {
        public CommandEffect Success => original.Prepared?.Success ?? original;

        public CommandEffect? Commit()
        {
            beforeCommit();
            return original.Prepared?.Commit();
        }

        public void Dispose() => original.Prepared?.Dispose();
    }
}
