using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Coordinator = Serve100.Host.Client110BakalRaidModule.Client110BakalRaidCoordinator;

namespace Serve100.Tests;

public static partial class Client110BakalRaidTests
{
    internal static IEnumerable<(string, Func<Task>)> Round2LifecycleCases()
    {
        yield return ("Bakal empty preparation promotes and reconnects with a single running wave timer", EmptyCountdownReconnect);
        yield return ("Bakal abort vote uses the original electorate across disconnect", AbortVoteAcrossDisconnect);
        yield return ("Bakal empty cleared raid reconnects to its auction and expires held seats", ClearedAuctionReconnect);
        yield return ("Bakal empty cleared raid expires without lobby traffic", EmptyClearedRaidExpiresWithoutTraffic);
    }

    private static T LifecycleField<T>(Coordinator coordinator, string name)
        => (T)typeof(Coordinator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coordinator)!;

    private static Coordinator.BakalRaidInstance GetLifecycleRaid(Coordinator coordinator, BakalHarness harness)
        => LifecycleField<Dictionary<uint, Coordinator.BakalRaidInstance>>(coordinator, "_raidsByWireId")
            [coordinator.TryGetRaidId(harness.Context.Session.Id)!.Value];

    private static async Task EmptyCountdownReconnect()
    {
        var options = new Client110BakalRaidOptions(StrictGates: false, StartCountdownSeconds: 3, EnableInvaderWaveTimer: true);
        var coordinator = new Coordinator(options);
        await using var original = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var returned = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await original.SendAsync(656, BuildC656(8, "Countdown", hard: 0, modeRadio: 0), seq: 1);
        var raid = GetLifecycleRaid(coordinator, original);
        raid.StartRaid(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 3600, startInPreparingState: true);
        raid.Members[0].RemainingPotionCount = 3;
        await coordinator.ClosedAsync(original.Context.Session, [], CancellationToken.None);
        try
        {
            Check.True(await coordinator.CompleteStartCountdownAsync(raid.WireRaidId, original.Context, CancellationToken.None));
            Check.Equal(Client110BakalRaidModule.RaidStateRunning, raid.StateRaw);
            var frames = await returned.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 2);
            Check.Equal(raid.WireRaidId, coordinator.TryGetRaidId(returned.Context.Session.Id));
            Check.True(frames.Any(frame => frame.Opcode == Client110BakalRaidPackets.PotionLimitNoticeOpcode
                && frame.Body.SequenceEqual(new PacketWriter(4).U32(3).Bytes())));
            var timer = raid.WaveLoopCts;
            Check.True(timer is not null, "The restored raid requires a wave loop.");
            await returned.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 3);
            Check.True(ReferenceEquals(timer, raid.WaveLoopCts));
            await WaitForLifecycleAsync(coordinator, () => raid.InvaderLanes.Any(lane => lane.WaveCount > 0),
                "The real wave timer must spawn a wave after reconnect.");
        }
        finally
        {
            raid.StopWaveLoop();
        }
    }

    private static byte[] BuildLifecycleVote(byte choice, uint voteId)
        => new PacketWriter(18).Raw(new byte[13]).U8(choice).U32(voteId).Bytes();

    private static async Task AbortVoteAcrossDisconnect()
    {
        var options = new Client110BakalRaidOptions(StrictGates: false, EnableInvaderWaveTimer: false);
        var coordinator = new Coordinator(options);
        await using var a = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var b = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var c = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var d = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var e = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var f = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await a.SendAsync(656, BuildC656(8, "Vote", hard: 0, modeRadio: 0), seq: 1);
        var raid = GetLifecycleRaid(coordinator, a);
        BakalHarness[] players = [b, c, d, e, f];
        var sessions = LifecycleField<Dictionary<Guid, uint>>(coordinator, "_sessionToRaidId");
        for (int i = 0; i < players.Length; i++)
        {
            var session = players[i].Context.Session;
            ushort characterId = checked((ushort)(1002 + i));
            raid.Members.Add(new Coordinator.BakalMemberRecord(session.Id, $"vote:{i}", characterId,
                $"V{i}", "V"u8.ToArray(), 0, 0, 110, (byte)(1 + (i + 1) / 4), (byte)((i + 1) % 4)));
            sessions.Add(session.Id, raid.WireRaidId);
        }
        raid.StartRaid(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 3600);

        await a.SendAsync(2088, BuildLifecycleVote(1, 0), seq: 2);
        uint voteId = raid.ActiveVote!.VoteId;
        await b.SendAsync(2088, BuildLifecycleVote(1, voteId), seq: 3);
        await coordinator.ClosedAsync(b.Context.Session, [], CancellationToken.None);
        await c.SendAsync(2088, BuildLifecycleVote(1, voteId), seq: 4);
        Check.Equal(Client110BakalRaidModule.RaidStateRunning, raid.StateRaw);
        Check.Equal(voteId, raid.ActiveVote!.VoteId);

        await d.SendAsync(2088, BuildLifecycleVote(2, voteId), seq: 5);
        await e.SendAsync(2088, BuildLifecycleVote(2, voteId), seq: 6);
        await f.SendAsync(2088, BuildLifecycleVote(2, voteId), seq: 7);
        Check.True(raid.ActiveVote is null, "Three no votes must reject the six-seat vote.");
        Check.Equal(Client110BakalRaidModule.RaidStateRunning, raid.StateRaw);

        await a.SendAsync(2088, BuildLifecycleVote(1, 0), seq: 8);
        voteId = raid.ActiveVote!.VoteId;
        await c.SendAsync(2088, BuildLifecycleVote(1, voteId), seq: 9);
        await d.SendAsync(2088, BuildLifecycleVote(1, voteId), seq: 10);
        Check.Equal(Client110BakalRaidModule.RaidStateRecruiting, raid.StateRaw);
    }

    private static async Task ClearedAuctionReconnect()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var options = new Client110BakalRaidOptions(StrictGates: false, EnableInvaderWaveTimer: false,
            EnableAuctionTimer: true, EnableLastBlowTransition: false, MinimalDungeonClearCount: 0, Clock: clock);
        var coordinator = new Coordinator(options);
        await using var original = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var returned = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await using var expired = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await original.SendAsync(656, BuildC656(8, "Auction", hard: 0, modeRadio: 0), seq: 1);
        await original.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        await original.SendAsync(658, [], seq: 3);
        var raid = GetLifecycleRaid(coordinator, original);
        Check.True(await coordinator.CommitDungeonClearAsync(original.Context, 100003149u, sequence: 4, CancellationToken.None));
        Check.Equal(Client110BakalRaidModule.RaidStateCleared, raid.StateRaw);
        var auction = raid.Auction!;
        var currentLot = auction.CurrentLot!;
        currentLot.HighestPrice = currentLot.StartPrice + 1;
        currentLot.HighestBidderUid = raid.Members[0].CharacterId;
        currentLot.HighestBidderSessionId = original.Context.Session.Id;
        currentLot.HighestBidderNameBytes = raid.Members[0].NameBytes;
        try
        {
            await coordinator.ClosedAsync(original.Context.Session, [], CancellationToken.None);
            Check.Equal(1, raid.DisconnectedSlots.Count);
            Check.True(!auction.Closed);
            Check.True(auction.TimerCts is null, "An empty auction has no live timer anchor.");
            long due = auction.LotDueUnixSec;

            var frames = await returned.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 5);
            Check.Equal(raid.WireRaidId, coordinator.TryGetRaidId(returned.Context.Session.Id));
            Check.True(ReferenceEquals(auction, raid.Auction), "Reconnect must preserve the existing auction.");
            Check.True(auction.TimerCts is not null, "Reconnect must resume a missing auction timer.");
            Check.Equal(due, auction.LotDueUnixSec);
            Check.True(ReferenceEquals(currentLot, auction.CurrentLot));
            Check.Equal(original.Context.Session.Id, currentLot.HighestBidderSessionId);
            Check.True(frames.Any(frame => frame.Class == 1 && frame.Sequence == 0
                && frame.Opcode == Client110BakalRaidPackets.BiddingBidOpcode));
            foreach (ushort opcode in new[] { Client110BakalRaidPackets.BiddingItemsNoticeOpcode,
                         Client110BakalRaidPackets.BiddingJoinStateNoticeOpcode, Client110BakalRaidPackets.BiddingStartNoticeOpcode })
                Check.True(frames.Any(frame => frame.Class == 0 && frame.Opcode == opcode), $"Missing auction reconnect notification {opcode}.");

            var timer = auction.TimerCts;
            await returned.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 6);
            Check.True(ReferenceEquals(timer, auction.TimerCts), "Repeated rejoin must use the same timer.");

            await coordinator.ClosedAsync(returned.Context.Session, [], CancellationToken.None);
            // A final lot may finish after the last disconnect has already reserved a seat.
            auction.Closed = true;
            raid.CardCompletion = new Coordinator.BakalCardCompletion();
            var ended = await expired.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 7);
            Check.Equal(1, raid.DisconnectedSlots.Count);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(expired.Context.Session.Id));
            Check.True(ended.Any(frame => frame.Class == 1 && frame.Opcode == Client110BakalRaidPackets.RejoinOpcode
                && frame.Body[0] == 0));
            clock.AdvanceSeconds(options.ReconnectHoldSeconds);
            await expired.SendAsync(660, new PacketWriter(4).U32(raid.WireRaidId).Bytes(), seq: 8);
            Check.Equal((uint?)null, coordinator.TryGetRaidId(expired.Context.Session.Id));
            Check.True(!LifecycleField<Dictionary<uint, Coordinator.BakalRaidInstance>>(coordinator, "_raidsByWireId")
                .ContainsKey(raid.WireRaidId), "The empty raid must be removed when the final held seat expires.");
        }
        finally
        {
            raid.StopWaveLoop();
        }
    }

    private static async Task EmptyClearedRaidExpiresWithoutTraffic()
    {
        var options = new Client110BakalRaidOptions(StrictGates: false, EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false, EnableLastBlowTransition: false, MinimalDungeonClearCount: 0, ReconnectHoldSeconds: 2);
        var coordinator = new Coordinator(options);
        await using var original = await CreateHarnessAsync(82, 152, 2, options, coordinator);
        await original.SendAsync(656, BuildC656(8, "IdleAuction", hard: 0, modeRadio: 0), seq: 1);
        await original.SendAsync(661, new PacketWriter(12).U32(0).U32(1001).U32(1).Bytes(), seq: 2);
        await original.SendAsync(658, [], seq: 3);
        var raid = GetLifecycleRaid(coordinator, original);
        Check.True(await coordinator.CommitDungeonClearAsync(original.Context, 100003149u, sequence: 4, CancellationToken.None));
        await coordinator.ClosedAsync(original.Context.Session, [], CancellationToken.None);

        var raids = LifecycleField<Dictionary<uint, Coordinator.BakalRaidInstance>>(coordinator, "_raidsByWireId");
        Check.True(raids.ContainsKey(raid.WireRaidId));
        await WaitForLifecycleAsync(coordinator, () => !raids.ContainsKey(raid.WireRaidId),
            "A fully disconnected auction must expire without another request.");
        Check.True(raid.EmptyHoldCts is null && raid.Auction?.TimerCts is null);
    }

    private static async Task WaitForLifecycleAsync(Coordinator coordinator, Func<bool> predicate, string failure)
    {
        var gate = LifecycleField<object>(coordinator, "_gate");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                lock (gate)
                {
                    if (predicate())
                        return;
                }
                await Task.Delay(25, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            Check.True(false, failure);
        }
    }
}
