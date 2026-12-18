using System.Collections.Immutable;
using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Coordinator = Serve100.Host.Client110BakalRaidModule.Client110BakalRaidCoordinator;

namespace Serve100.Tests;

internal static class Client110RaidFlowAuctionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Bakal auction continues for peers when its notification anchor disconnects", AnchorDisconnect);
        yield return ("Bakal auction retains the award after committed gold debit notification fails", DebitNotificationFails);
        yield return ("Bakal reward delivery retries the remaining batch after a failed delivery", DeliveryBatchFails);
        yield return ("Bakal auction advances as unsold when the buyer closes before queued debit", BuyerClosesBeforeDebit);
        yield return ("Bakal immediate bid cannot settle a replacement auction", ReplacementAuctionIsUntouched);
        yield return ("Bakal final clear sender failure still presents peer rewards and starts auction", () => ClearSenderFailure(588));
        yield return ("Bakal final clear camp send failure still returns peers before their result", () => ClearSenderFailure(23));
        yield return ("Bakal peer return cancellation does not escape the healthy clear initiator", ClearPeerReturnCancellation);
        yield return ("Bakal failed clear result replay remains pending until successful delivery", () => ClearReplayFailure(useCompletedSend: false));
        yield return ("Bakal clear replay consumes pending only after completed transport", () => ClearReplayFailure(useCompletedSend: true));
    }

    private static async Task AnchorDisconnect()
    {
        await using var fixture = await Fixture.Create();
        fixture.Raid.Auction = new([new(100, 1, 10, false, 0)], [], 0) { CurrentLotIndex = -1, InBreak = true };
        fixture.FailOpcode = 2067;
        Check.True(await fixture.Coordinator.AdvanceAuctionTimerAsync(fixture.Anchor, 0, default));
        Check.True(fixture.PeerFrames.Any(f => f.Class == 0 && f.Opcode == 2067 && f.Body.Any(b => b != 0)),
            "A failed anchor cannot prevent another member receiving the lot opening.");
        fixture.Raid.Auction.LotDueUnixSec = 0;
        fixture.FailOpcode = 1901;
        Check.True(await fixture.Coordinator.AdvanceAuctionTimerAsync(fixture.Anchor, 0, default));
        Check.True(fixture.Raid.Auction.Closed);
        Check.True(fixture.PeerFrames.Any(f => f.Class == 1 && f.Opcode == 1901));
        Check.True(fixture.PeerFrames.Any(f => f.Class == 0 && f.Opcode == 2067 && f.Body.All(b => b == 0)));
    }

    private static async Task DebitNotificationFails()
    {
        await using var fixture = await Fixture.Create();
        var lot = fixture.WinningLot();
        fixture.Raid.Auction = new([lot], [], 0);
        fixture.FailOpcode = 13;
        Check.True(await fixture.Coordinator.SettleCurrentAuctionLotAsync(fixture.Anchor, 7, default));
        Check.Equal(900L, fixture.Anchor.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(1, fixture.Delivered.Count(g => g.ContentCode == "bakal_raid_auction"));
        Check.Equal(1, fixture.Delivered.Count(g => g.ContentCode == "bakal_raid_auction_dividend"));
        Check.True(fixture.AwardQueuedBeforeBagNotification, "The award must be registered before the first post-debit notification.");
        Check.True(fixture.Raid.Auction.Closed);
        Check.True(!await fixture.Coordinator.SettleCurrentAuctionLotAsync(fixture.Anchor, 8, default));
        Check.Equal(900L, fixture.Anchor.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
    }

    private static async Task DeliveryBatchFails()
    {
        await using var fixture = await Fixture.Create();
        var enqueue = typeof(Coordinator).GetMethod("EnqueueRewardLocked", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int i = 0; i < 3; i++)
            enqueue.Invoke(fixture.Coordinator, [fixture.Account.Account, fixture.Account.Selected!.Id,
                new Client110LegionRewardGrant($"batch:{i}", "test", "test", "test", "test", [(100u, 1u)])]);
        fixture.FailGrant = "batch:1";
        try { await fixture.Coordinator.FlushPendingRewardsIfReadyAsync(fixture.Anchor, 0, default); }
        catch (IOException) { }
        fixture.FailGrant = null;
        await fixture.Coordinator.FlushPendingRewardsIfReadyAsync(fixture.Anchor, 0, default);
        Check.Equal(3, fixture.Delivered.Count);
        Check.Equal(3, fixture.Delivered.Select(g => g.DeliveryKey).Distinct().Count());
        Check.True(!fixture.Coordinator.HasPendingRewards(fixture.Anchor));
    }

    private static async Task BuyerClosesBeforeDebit()
    {
        await using var fixture = await Fixture.Create();
        fixture.Raid.Auction = new([fixture.WinningLot()], [], 0);
        var blocker = new Hold(new(TaskCreationOptions.RunContinuationsAsynchronously));
        var pending = fixture.Anchor.Session.SubmitAsync(blocker);
        await blocker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var settlement = fixture.Coordinator.SettleCurrentAuctionLotAsync(fixture.Anchor, 0, default).AsTask();
        await fixture.Anchor.Session.DisposeAsync();
        try { await pending; } catch (OperationCanceledException) { }
        Check.True(await settlement.WaitAsync(TimeSpan.FromSeconds(5)));
        Check.Equal(1000L, fixture.Anchor.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0, fixture.Delivered.Count);
        Check.True(fixture.Raid.Auction.Closed);
        Check.True(fixture.PeerFrames.Any(f => f.Class == 1 && f.Opcode == 1901));
    }

    private static async Task ReplacementAuctionIsUntouched()
    {
        await using var fixture = await Fixture.Create();
        fixture.Raid.Auction = new([new(100, 1, 10, false, 0)], [], long.MaxValue);
        var replacement = new Coordinator.BakalAuctionState([fixture.WinningLot()], [], 0);
        fixture.OnAnchorFrame = frame =>
        {
            if (frame.Class == 1 && frame.Opcode == 1901)
                fixture.Raid.Auction = replacement;
        };
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1901, 9, false,
            new PacketWriter().U8(1).U32(100).Bytes(), []);
        var result = await fixture.Coordinator.HandleBidAsync(packet, fixture.Anchor, default);
        Check.Equal("Client110BakalBidAccepted", result.Outcome);
        Check.True(!replacement.CurrentLot!.Settled && !replacement.Closed);
        Check.Equal(1000L, fixture.Anchor.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0, fixture.Delivered.Count);
    }

    private static async Task ClearSenderFailure(ushort failedOpcode)
    {
        await using var fixture = await Fixture.Create(enableAuctionTimer: true);
        var outbound = new List<(ushort, byte[])>();
        typeof(Coordinator).GetMethod("CompleteRaidAndOpenAuctionLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Coordinator, [fixture.Raid, outbound, true]);
        fixture.FailOpcode = failedOpcode;
        var finish = typeof(Coordinator).GetMethod("FinishDungeonClearBroadcastAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool anchorReturnFailed = false;
        try
        {
            Check.True(await (ValueTask<bool>)finish.Invoke(fixture.Coordinator,
                [fixture.Anchor, (ushort)7, outbound, new List<Guid> { fixture.Anchor.Session.Id, fixture.Peer.Session.Id },
                    true, 321u, null, true, CancellationToken.None, true])!);
        }
        catch (OperationCanceledException) when (failedOpcode == 23)
        {
            anchorReturnFailed = true;
        }
        Check.Equal(failedOpcode == 23, anchorReturnFailed);
        AssertClearPacketOrder(fixture.PeerFrames);
        Check.True(fixture.Raid.Auction!.TimerCts is not null, "Committed clear must start its enabled auction timer.");
        Check.True(fixture.Raid.PendingClearResultReplaySessions.Contains(fixture.Anchor.Session.Id));
    }

    private static async Task ClearPeerReturnCancellation()
    {
        await using var fixture = await Fixture.Create(enableAuctionTimer: true);
        await fixture.Peer.Session.SubmitAsync(new Seed([new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(152, 3, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId }]));
        fixture.PeerReturnStarted = fixture.Peer.Session.Cancel;
        var outbound = new List<(ushort, byte[])>();
        typeof(Coordinator).GetMethod("CompleteRaidAndOpenAuctionLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Coordinator, [fixture.Raid, outbound, true]);

        var finish = typeof(Coordinator).GetMethod("FinishDungeonClearBroadcastAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Check.True(await (ValueTask<bool>)finish.Invoke(fixture.Coordinator,
            [fixture.Anchor, (ushort)7, outbound, new List<Guid> { fixture.Anchor.Session.Id, fixture.Peer.Session.Id },
                true, 321u, null, true, CancellationToken.None, true])!);

        Check.True(fixture.Anchor.Session.Snapshot.Active);
        Check.True(!fixture.Peer.Session.Snapshot.Active);
        Check.True(fixture.PeerDiagnostics.Contains("Client110BakalClearReturnFailed"));
        Check.True(fixture.Raid.PendingClearResultReplaySessions.Contains(fixture.Peer.Session.Id));
        Check.True(!fixture.PeerFrames.Any(f => f.Opcode is 588 or 587), "A canceled peer must not be presented as returned.");
        Check.True(fixture.Raid.Auction!.TimerCts is not null);
        AssertClearPacketOrder(fixture.AnchorFrames);
    }

    private static void AssertClearPacketOrder(List<WirePacket> frames)
    {
        int area = frames.FindIndex(f => f is { Class: 0, Opcode: 23 });
        int town = frames.FindIndex(f => f is { Class: 0, Opcode: 24 });
        int result = frames.FindIndex(f => f is { Class: 0, Opcode: 588 });
        int cards = frames.FindIndex(f => f is { Class: 0, Opcode: 587 });
        Check.True(area >= 0 && area < town && town < result && result < cards, "Expected N23, N24, N588 and N587 in order.");
        Check.Bytes([0, 3], frames.Where(frame => frame is { Class: 0, Opcode: 587 }).Select(frame => frame.Body[0]).ToArray());
    }

    private static async Task ClearReplayFailure(bool useCompletedSend)
    {
        await using var fixture = await Fixture.Create();
        var outbound = new List<(ushort, byte[])>();
        typeof(Coordinator).GetMethod("CompleteRaidAndOpenAuctionLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Coordinator, [fixture.Raid, outbound, true]);
        fixture.Raid.PendingClearResultReplaySessions.Add(fixture.Anchor.Session.Id);
        await fixture.Anchor.Session.SubmitAsync(new Seed([new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(152, 2, 480, 240, 0)) { SpecialChannelId = Client110BakalRaidPackets.ChannelId }]));
        RouteContext recipient = fixture.Anchor;
        bool failCompleted = useCompletedSend;
        int completedSendAttempts = 0;
        if (useCompletedSend)
        {
            recipient = recipient with
            {
                SendCompletedAsync = (raw, _, token) =>
                {
                    completedSendAttempts++;
                    var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    if (failCompleted && frame.Opcode == 588)
                        throw new IOException("Injected failure after the result entered the transport");
                    return fixture.Anchor.SendAsync(raw, token);
                }
            };
        }
        else
        {
            fixture.FailOpcode = 588;
        }

        var replay = typeof(Coordinator).GetMethod("ReplayPendingClearResultIfReadyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try { await (ValueTask)replay.Invoke(fixture.Coordinator, [recipient, (ushort)1, CancellationToken.None, false])!; }
        catch (OperationCanceledException) when (!useCompletedSend) { }
        catch (IOException) when (useCompletedSend) { }
        Check.True(fixture.Raid.PendingClearResultReplaySessions.Contains(fixture.Anchor.Session.Id),
            "Failed result delivery must not consume the pending replay.");
        fixture.FailOpcode = null;
        failCompleted = false;
        await (ValueTask)replay.Invoke(fixture.Coordinator, [recipient, (ushort)2, CancellationToken.None, false])!;
        Check.True(!fixture.Raid.PendingClearResultReplaySessions.Contains(fixture.Anchor.Session.Id));
        Check.Bytes([0, 3], fixture.AnchorFrames.Where(frame => frame is { Class: 0, Opcode: 587 }).Select(frame => frame.Body[0]).ToArray());
        if (useCompletedSend)
            Check.True(completedSendAttempts > 0);
        int successfulResults = fixture.AnchorFrames.Count(f => f.Opcode == 588);
        await (ValueTask)replay.Invoke(fixture.Coordinator, [recipient, (ushort)3, CancellationToken.None, false])!;
        Check.Equal(1, successfulResults);
        Check.Equal(successfulResults, fixture.AnchorFrames.Count(f => f.Opcode == 588));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public Coordinator Coordinator = null!;
        public Coordinator.BakalRaidInstance Raid = null!;
        public RouteContext Anchor = null!, Peer = null!;
        public LocalAccountSnapshot Account = null!;
        public ushort? FailOpcode;
        public string? FailGrant;
        public bool AwardQueuedBeforeBagNotification;
        public Action<WirePacket>? OnAnchorFrame;
        public Action? PeerReturnStarted;
        public List<string> PeerDiagnostics = [];
        public List<WirePacket> PeerFrames = [];
        public List<WirePacket> AnchorFrames = [];
        public List<Client110LegionRewardGrant> Delivered = [];

        public static async Task<Fixture> Create(bool enableAuctionTimer = false)
        {
            var result = new Fixture();
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            var chain = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(), new EmptyTemplates(), new SeedExecutor());
            var anchorSession = new GameSession(32, chain);
            var peerSession = new GameSession(32, new SeedExecutor(() => result.PeerReturnStarted?.Invoke()));
            var profile = new LocalGameplayProfile([], new(0, 50, 0, 1, 156, 156, 20261130, 100, 100), LocalQuestState.Empty, Initialized: true);
            var stats = new LocalCharacterStats(new Dictionary<string, long>
            {
                ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
                ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
                ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
                ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
                ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
                ["jump_power"] = 100, ["weight"] = 1000
            }.ToImmutableDictionary());
            var character = new LocalCharacter(1001, 0, "Buyer", 0, 110, 1700000000, 1,
                stats, 38, 1, 500, 200, 0, 0, new string('B', 64)) { Gameplay = profile };
            result.Account = new("cloud:1001", anchorSession.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var assets = new LocalAssetsSnapshot(anchorSession.Id, 1, character.Id, 1, []) { Gold = 1000 };
            store.Seed(result.Account, assets);
            await anchorSession.SubmitAsync(new Seed([result.Account, assets]));
            var otherChar = character with { Id = 1002, Name = "Peer" };
            var peerAccount = new LocalAccountSnapshot("cloud:1002", peerSession.Id, 1, LocalEntryPhase.TownReady, [otherChar], otherChar);
            await peerSession.SubmitAsync(new Seed([peerAccount]));
            result.Anchor = new(anchorSession, (raw, _) =>
            {
                var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                result.OnAnchorFrame?.Invoke(frame);
                if (frame.Opcode == 13)
                    result.AwardQueuedBeforeBagNotification = result.Coordinator.HasPendingRewards(result.Anchor);
                if (frame.Opcode == result.FailOpcode)
                    throw new OperationCanceledException("Injected disconnected notification anchor");
                result.AnchorFrames.Add(frame);
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true,
                FindOnlinePeer = id => id == peerSession.Id ? result.Peer : null
            };
            result.Peer = new(peerSession, (raw, _) =>
            {
                result.PeerFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (kind, _) =>
            {
                result.PeerDiagnostics.Add(kind);
                return ValueTask.CompletedTask;
            })
            {
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in frames)
                        result.PeerFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                },
                FindOnlinePeer = id => id == anchorSession.Id ? result.Anchor : null
            };
            result.Coordinator = new(new(EnableAuctionTimer: enableAuctionTimer, EnableInvaderWaveTimer: false, MinimalDungeonClearCount: 0, AuctionBreakSeconds: 0),
                rewardGranter: (_, grant, _) =>
                {
                    if (grant.DeliveryKey == result.FailGrant) throw new IOException("Injected delivery failure");
                    result.Delivered.Add(grant);
                    return ValueTask.FromResult(true);
                });
            var leader = new Coordinator.BakalMemberRecord(anchorSession.Id, result.Account.Account, 1001, "Buyer", "Buyer"u8.ToArray(), 0, 0, 110, 1, 0);
            result.Raid = new(321, "Auction"u8.ToArray(), false, 0, 0, leader, Client110BakalRaidModule.DefaultDungeons.ToImmutableArray(), 1);
            result.Raid.Members.Add(new(peerSession.Id, peerAccount.Account, 1002, "Peer", "Peer"u8.ToArray(), 0, 0, 110, 2, 0));
            Field<Dictionary<uint, Coordinator.BakalRaidInstance>>(result.Coordinator, "_raidsByWireId").Add(321, result.Raid);
            foreach (var member in result.Raid.Members)
                Field<Dictionary<Guid, uint>>(result.Coordinator, "_sessionToRaidId").Add(member.SessionId, 321);
            return result;
        }

        public Coordinator.BakalAuctionLot WinningLot() => new(100, 1, 10, false, 0)
        {
            HighestBidderUid = 1001, HighestBidderSessionId = Anchor.Session.Id,
            HighestBidderAccount = Account.Account, HighestBidderNameBytes = "Buyer"u8.ToArray(), HighestPrice = 100
        };
        public async ValueTask DisposeAsync()
        {
            Raid.Auction?.StopTimer();
            Raid.StopWaveLoop();
            await Anchor.Session.DisposeAsync();
            await Peer.Session.DisposeAsync();
        }
    }
    private static T Field<T>(Coordinator coordinator, string name)
        => (T)typeof(Coordinator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coordinator)!;
    private sealed record Seed(ImmutableArray<IModuleState> StateChanges) : SessionCommand;
    private sealed record Hold(TaskCompletionSource Entered) : SessionCommand;
    private sealed record Seeded(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome { public string Status => "Seed"; }
    private sealed class SeedExecutor(Action? returnStarted = null) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is Seed seed) return new("Seed", new Seeded(seed.StateChanges));
            if (command is LocalSpecialLobbyTeleportCommand && returnStarted is not null)
            {
                returnStarted();
                token.ThrowIfCancellationRequested();
            }
            if (command is Hold hold)
            {
                hold.Entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            throw new NotSupportedException();
        }
    }
    private sealed class EmptyTemplates : ILocalItemTemplates { public LocalItemTemplate? Get(uint id) => null; }
}
