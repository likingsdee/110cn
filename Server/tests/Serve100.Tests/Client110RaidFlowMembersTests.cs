using System.Collections.Immutable;
using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Coordinator = Serve100.Host.Client110BakalRaidModule.Client110BakalRaidCoordinator;

namespace Serve100.Tests;

internal static class Client110RaidFlowMembersTests
{
    private const uint RaidId = 1234;
    private const uint TicketId = Client110EndgameEntryCostHelper.BakalEntryTicketItemId;
    private static readonly TicketTemplates Templates = new();

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Bakal reconnect preserves combat progress and potion wire projection", ReconnectPreservesProgress);
        yield return ("110CN Bakal start rejects changed party slots and refunds charges", ChangedRosterRejectsStart);
        yield return ("110CN Bakal refunded admission receives a fresh charge receipt on retry", RefundedAdmissionChargesAgain);
        yield return ("110CN Bakal queued admission fences a character selection change", QueuedAdmissionRejectsCharacterChange);
        yield return ("110CN Bakal bag send failure retains a committed admission", BagSendFailureDoesNotUndoAdmission);
        yield return ("110CN Bakal queued refund and auction debit stay bound to the original character", QueuedCommerceRejectsCharacterChange);
        yield return ("GameSession cancellation recovery preserves definitive owner outcomes", DefinitiveOwnerOutcomesSurviveCancellation);
    }

    private static async Task ReconnectPreservesProgress()
    {
        var coordinator = CreateCoordinator();
        var previous = new AdmissionPlayer(1001);
        var reconnect = new AdmissionPlayer(1001);
        await using var oldSession = previous.Session;
        await using var newSession = reconnect.Session;
        await reconnect.SeedAsync();
        var raid = RegisterRaid(coordinator, previous);
        raid.StartRaid(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 3600);
        var original = raid.Members.Single();
        original.ClearedDungeonCount = 2;
        original.RemainingPotionCount = 3;
        original.PalaceRetryAvailableUnixSec = 300;
        original.ReviveCount = 2;
        original.LastDeathUnixSec = 100;
        original.NextReviveAllowedUnixSec = 110;
        original.CombatStats[0] = 12345;

        await coordinator.ClosedAsync(oldSession, [], default);
        var result = await coordinator.HandleRejoinAsync(
            Packet(Client110BakalRaidPackets.RejoinOpcode, BitConverter.GetBytes(RaidId)), reconnect.Context(), default);

        Check.Equal("Client110BakalRejoined", result.Outcome);
        Check.Equal(0, raid.DisconnectedSlots.Count);
        var restored = raid.Members.Single();
        Check.Equal(newSession.Id, restored.SessionId);
        Check.Equal(2u, restored.ClearedDungeonCount);
        Check.Equal(3u, restored.RemainingPotionCount);
        Check.Equal(300L, restored.PalaceRetryAvailableUnixSec);
        Check.Equal(2u, restored.ReviveCount);
        Check.Equal(100L, restored.LastDeathUnixSec);
        Check.Equal(110L, restored.NextReviveAllowedUnixSec);
        Check.Equal(12345ul, restored.CombatStats[0]);
        var potion = reconnect.Frames.Single(f => f.Opcode == Client110BakalRaidPackets.PotionLimitNoticeOpcode);
        Check.Equal(3u, BitConverter.ToUInt32(potion.Body));
    }

    private static async Task ChangedRosterRejectsStart()
    {
        var leader = new AdmissionPlayer(1001);
        var peer = new AdmissionPlayer(1002);
        await using var leaderSession = leader.Session;
        await using var peerSession = peer.Session;
        await leader.SeedAsync();
        await peer.SeedAsync();
        var coordinator = CreateCoordinator();
        var raid = RegisterRaid(coordinator, leader, peer);
        var peerContext = peer.Context();
        var leaderContext = leader.Context(peerContext);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.BeforeCharge = async () =>
        {
            entered.TrySetResult();
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        };

        var start = coordinator.HandleStartAsync(Packet(Client110BakalRaidPackets.StartOpcode), leaderContext, default).AsTask();
        try
        {
            var first = await Task.WhenAny(start, entered.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Check.True(first == entered.Task, $"Start finished before peer debit: {(start.IsCompletedSuccessfully ? start.Result : null)}; {leader.LastAdmissionOutcome}");
            // Real C661 while the captured teammate is blocked in the asset step.
            var assign = await coordinator.HandleManagerAsync(Packet(Client110BakalRaidPackets.ManagerOpcode,
                new PacketWriter(12).U32(1).U32(peer.CharacterId).U32(3).Bytes()), leaderContext, default);
            Check.Equal("Client110BakalManagerUpdated", assign.Outcome);
        }
        finally
        {
            gate.TrySetResult();
        }

        Check.Equal("Client110BakalStartRejected", (await start.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Check.Equal(0, raid.ChargedTicketMembers.Count);
        Check.Equal(1u, leader.Tickets);
        Check.Equal(1u, peer.Tickets);
    }

    private static async Task RefundedAdmissionChargesAgain()
    {
        var leader = new AdmissionPlayer(1001);
        var peer = new AdmissionPlayer(1002) { RejectCharge = true };
        await using var leaderSession = leader.Session;
        await using var peerSession = peer.Session;
        await leader.SeedAsync();
        await peer.SeedAsync();
        var coordinator = CreateCoordinator();
        var raid = RegisterRaid(coordinator, leader, peer);
        var context = leader.Context(peer.Context());
        var packet = Packet(Client110BakalRaidPackets.StartOpcode);
        Check.Equal("Client110BakalStartRejected", (await coordinator.HandleStartAsync(packet, context, default)).Outcome);
        Check.Equal(1u, leader.Tickets);
        peer.RejectCharge = false;
        var retried = await coordinator.HandleStartAsync(packet, context, default);
        Check.True(retried.Outcome == "Client110BakalRaidStarted", $"Retry returned {retried}; {leader.LastAdmissionOutcome}; {peer.LastAdmissionOutcome}");
        Check.Equal(2, leader.AdmissionReceiptCount);
        Check.Equal(2, raid.ChargedTicketMembers.Count);
        Check.Equal(0u, leader.Tickets);
    }

    private static async Task BagSendFailureDoesNotUndoAdmission()
    {
        var leader = new AdmissionPlayer(1001) { DropFirstBagProjection = true };
        await using var leaderSession = leader.Session;
        await leader.SeedAsync();
        var coordinator = CreateCoordinator();
        var raid = RegisterRaid(coordinator, leader);

        var result = await coordinator.HandleStartAsync(Packet(Client110BakalRaidPackets.StartOpcode), leader.Context(), default);
        Check.Equal("Client110BakalRaidStarted", result.Outcome);
        Check.True(!leader.DropFirstBagProjection, "The injected bag projection failure should have occurred");
        Check.Equal(1, leader.AdmissionReceiptCount);
        Check.Equal(1, raid.ChargedTicketMembers.Count);
        Check.Equal(0u, leader.Tickets);
    }

    private static async Task DefinitiveOwnerOutcomesSurviveCancellation()
    {
        for (int i = 0; i < 16; i++)
        {
            var executor = new ClosingPreparedExecutor();
            await using var session = new GameSession(1, executor);
            executor.Prepared.Close = session.Cancel;
            var submitted = session.SubmitAsync(new ObserveFrameCommand("commit and close"));
            executor.Release.SetResult();
            var result = await submitted.WaitAsync(TimeSpan.FromSeconds(5));
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal("Seeded", result.Status);
            Check.Equal(1, executor.Prepared.CommitCount);
            Check.True(!session.Snapshot.Active);
        }

        var fault = new IOException("Uncertain commit");
        var failed = new ClosingPreparedExecutor(fault);
        await using (var session = new GameSession(1, failed))
        {
            var submitted = session.SubmitAsync(new ObserveFrameCommand("fault and close"));
            failed.Release.SetResult();
            await Check.ThrowsAsync<IOException>(async () =>
            {
                try { await submitted.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (IOException observed)
                {
                    Check.True(ReferenceEquals(fault, observed));
                    throw;
                }
            });
            Check.True(ReferenceEquals(fault, session.UncertainCommit?.Cause));
        }

        var pending = new ClosingPreparedExecutor();
        await using (var session = new GameSession(1, pending))
        {
            var submitted = session.SubmitAsync(new ObserveFrameCommand("close before commit"));
            session.Cancel();
            pending.Release.SetResult();
            await Check.ThrowsAsync<OperationCanceledException>(async () => await submitted.WaitAsync(TimeSpan.FromSeconds(5)));
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal(0, pending.Prepared.CommitCount);
        }
    }

    private sealed class ClosingPreparedExecutor(IOException? error = null) : ICommandExecutor
    {
        public TaskCompletionSource Release { get; } = new();
        public ClosingPreparedEffect Prepared { get; } = new(error);

        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            await Release.Task.WaitAsync(token);
            return new("CommitProbe", Prepared: Prepared);
        }
    }

    private sealed class ClosingPreparedEffect(IOException? error) : IPreparedCommandEffect
    {
        public Action? Close { get; set; }
        public int CommitCount { get; private set; }
        public CommandEffect Success { get; } = new("CommitProbe", new Seeded([]));

        public CommandEffect? Commit()
        {
            CommitCount++;
            if (error is not null)
                throw error;
            return null;
        }

        // GameSession disposes the prepared effect immediately after publishing its result.
        public void Dispose() => Close?.Invoke();
    }

    private static async Task QueuedAdmissionRejectsCharacterChange()
    {
        var leader = new AdmissionPlayer(1001);
        var peer = new AdmissionPlayer(1002);
        await using var leaderSession = leader.Session;
        await using var peerSession = peer.Session;
        await leader.SeedAsync();
        await peer.SeedAsync();
        var coordinator = CreateCoordinator();
        var raid = RegisterRaid(coordinator, leader, peer);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var swap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var swapTask = peerSession.SubmitAsync(new SwapSelection(entered, swap));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var start = coordinator.HandleStartAsync(Packet(Client110BakalRaidPackets.StartOpcode),
            leader.Context(peer.Context()), default).AsTask();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (peerSession.QueuedCommands == 0 && !start.IsCompleted)
                await Task.Delay(5, deadline.Token);
            Check.True(peerSession.QueuedCommands > 0, $"Start finished before peer admission queued: {(start.IsCompletedSuccessfully ? start.Result : null)}; {leader.LastAdmissionOutcome}");
        }
        finally
        {
            swap.TrySetResult();
        }

        await swapTask.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Equal("Client110BakalStartRejected", (await start.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Check.Equal(1u, leader.Tickets);
        Check.Equal(1u, peer.Tickets);
        Check.Equal(0, peer.AdmissionReceiptCount);
        Check.Equal(0, raid.ChargedTicketMembers.Count);
    }

    private static async Task QueuedCommerceRejectsCharacterChange()
    {
        var member = new AdmissionPlayer(1001);
        await using var session = member.Session;
        await member.SeedAsync(withTicket: false);
        var original = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets = session.Snapshot.Get<LocalAssetsSnapshot>()! with { Gold = 100 };
        await member.SeedSelectionAsync(original, assets);
        var scope = new LocalCommerceOwnerScope(original.Account, original.OwnerGuid, original.Epoch, original.Selected!.Id, 0);
        var refund = new LocalSystemMailCommand("bakal:rollback-ticket:scope-test:1001",
            new("Raid", "Refund", "Entry ticket returned", 0, [new LocalAssetGrant(Templates.Get(TicketId)!, 1, new(0, 0))]),
            1700000000, PreferDirectBag: true)
        {
            ExpectedScope = scope
        };
        var debit = new LocalGoldDebitCommand("bakal:auction:scope-test:1001", 25, "Scope test")
        {
            ExpectedScope = scope
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var swap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var swapTask = session.SubmitAsync(new SwapSelection(entered, swap));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var queuedRefund = session.SubmitAsync(refund);
        var queuedDebit = session.SubmitAsync(debit);
        swap.TrySetResult();
        await swapTask.WaitAsync(TimeSpan.FromSeconds(5));
        var rejectedRefund = await queuedRefund.WaitAsync(TimeSpan.FromSeconds(5));
        var rejectedDebit = await queuedDebit.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(rejectedRefund.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.LeaseLost });
        Check.True(rejectedDebit.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.LeaseLost });
        Check.Equal(0u, member.Tickets);
        Check.Equal(100L, session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);

        await member.SeedSelectionAsync(original, assets);
        var retried = await session.SubmitAsync(refund);
        Check.True(retried.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered });
        Check.Equal(1u, member.Tickets);
        await session.SubmitAsync(refund);
        Check.Equal(1u, member.Tickets);
        var paid = await session.SubmitAsync(debit);
        Check.True(paid.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.GoldDebited });
        Check.Equal(75L, session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
    }

    private static Coordinator CreateCoordinator()
        => new(new(StrictGates: false, EnableInvaderWaveTimer: false, EnableAuctionTimer: false,
            StartCountdownSeconds: 0, EnforceEntryTicket: true, EntryTicketItemId: TicketId, ItemTemplates: Templates));
    private static Coordinator.BakalRaidInstance RegisterRaid(Coordinator coordinator, AdmissionPlayer leader, AdmissionPlayer? peer = null)
    {
        var dungeons = ReadField<ImmutableArray<Client110BakalDungeonSpec>>(coordinator, "_dungeons");
        var raid = new Coordinator.BakalRaidInstance(RaidId, "Test"u8.ToArray(), false, 0, 0,
            leader.Member(party: 1), dungeons, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (peer is not null)
            raid.Members.Add(peer.Member(party: 2));
        ReadField<Dictionary<uint, Coordinator.BakalRaidInstance>>(coordinator, "_raidsByWireId").Add(RaidId, raid);
        var memberships = ReadField<Dictionary<Guid, uint>>(coordinator, "_sessionToRaidId");
        foreach (var member in raid.Members)
            memberships.Add(member.SessionId, RaidId);
        return raid;
    }

    private static T ReadField<T>(Coordinator coordinator, string name)
        => (T)typeof(Coordinator).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coordinator)!;

    private static WirePacket Packet(ushort opcode, byte[]? body = null)
        => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 9, false, body ?? [], []);

    private sealed record SwapSelection(TaskCompletionSource Entered, TaskCompletionSource Continue) : SessionCommand;
    private sealed record Seed(ImmutableArray<IModuleState> State) : SessionCommand;
    private sealed record Seeded(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class AdmissionPlayer : ICommandExecutor
    {
        private readonly Client110BakalRaidTests.InMemoryBakalMailStore _store = new();
        private readonly LocalCommerceExecutor _commerce;

        public AdmissionPlayer(ushort characterId)
        {
            CharacterId = characterId;
            _commerce = new(_store, new Client110BakalRaidTests.DummyCommerceCatalog(), Templates,
                new LocalEntryExecutor(_store, new LocalEntryTests.SyntheticTemplates()));
            Session = new GameSession(64, this);
        }

        public ushort CharacterId { get; }
        public string Account => $"cloud:{CharacterId}";
        public GameSession Session { get; }
        public List<WirePacket> Frames { get; } = [];
        public int AdmissionReceiptCount => _store.CurrentAssets.Receipts.Keys.Count(k => k.StartsWith("endgame-admission:", StringComparison.Ordinal));
        public uint Tickets => _store.CurrentAssets.Items.Where(i => i.Template.TemplateId == TicketId).Aggregate(0u, (sum, item) => sum + item.Count);
        public bool RejectCharge { get; set; }
        public bool DropFirstBagProjection { get; set; }
        public Func<Task>? BeforeCharge { get; set; }
        public string? LastAdmissionOutcome { get; private set; }

        public Coordinator.BakalMemberRecord Member(byte party)
            => new(Session.Id, Account, CharacterId, "Probe", "Probe"u8.ToArray(), 0, 0, 110, party, 0);

        public Task<SessionResult> SeedAsync(bool withTicket = true)
        {
            var stats = new LocalCharacterStats(new Dictionary<string, long>
            {
                ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
                ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
                ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
                ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
                ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
                ["jump_power"] = 100, ["weight"] = 1000
            }.ToImmutableDictionary());
            var character = new LocalCharacter(CharacterId, 0, "Probe", 0, 110, 1700000000, 1, stats, 152, 1, 500, 220,
                0, 0, new string('0', 64))
            {
                Gameplay = new([], new(0, 0, 0, 1, 156, 156, 20261130, 10000, 8000), LocalQuestState.Empty, Initialized: true)
            };
            var account = new LocalAccountSnapshot(Account, Session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var assets = new LocalAssetsSnapshot(Session.Id, 1, CharacterId, 1, []);
            if (withTicket)
            {
                assets = LocalAssetMutations.PlanChange(account, assets,
                    [], [new LocalAssetGrant(Templates.Get(TicketId)!, 1, new(0, 0))], new());
                assets = LocalItemRules.WithItems(assets, assets.Items.Select(item => item with { InstanceId = Guid.NewGuid() }));
            }
            return SeedSelectionAsync(account, assets);
        }

        public Task<SessionResult> SeedSelectionAsync(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            _store.Seed(account, assets);
            return Session.SubmitAsync(new Seed([account, assets]));
        }
        public RouteContext Context(RouteContext? peer = null)
            => new(Session, (raw, _) =>
            {
                var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                if (DropFirstBagProjection && frame is { Class: 0, Opcode: 13 })
                {
                    DropFirstBagProjection = false;
                    throw new IOException("Injected N13 send failure after ticket commit");
                }
                Frames.Add(frame);
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                AuthenticatedAccount = Account,
                ChannelId = Client110BakalRaidPackets.ChannelId,
                Client110Bridge = true,
                FindOnlinePeer = sid => peer?.Session.Id == sid ? peer : null
            };

        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is Seed seed)
                return new("Seed", new Seeded(seed.State));
            if (command is SwapSelection swap)
            {
                swap.Entered.TrySetResult();
                await swap.Continue.Task.WaitAsync(token);
                var before = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var selected = before.Selected! with { Id = (ushort)(CharacterId + 10) };
                var account = before with { Selected = selected, Characters = [before.Selected!, selected] };
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()! with { CharacterId = selected.Id };
                _store.Seed(account, assets);
                return new("Seed", new Seeded([account, assets]));
            }
            if (command is LocalEndgameAdmissionCommand)
            {
                if (BeforeCharge is { } beforeCharge)
                    await beforeCharge();
                if (RejectCharge)
                {
                    var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                    return new("LocalCommerce", new LocalCommerceOutcome(LocalCommerceStatus.LeaseLost, account, null));
                }
            }
            if (command is not LocalCommerceCommand)
                return new("NoOp");
            var effect = await _commerce.ExecuteAsync(command, context, token);
            if (command is LocalEndgameAdmissionCommand
                && (effect.Prepared?.Success.Outcome ?? effect.Outcome) is LocalCommerceOutcome outcome)
                LastAdmissionOutcome = $"{outcome.Result}: {outcome.Reason}";
            return effect;
        }
    }

    private sealed class TicketTemplates : ILocalItemTemplates
    {
        private readonly LocalItemTemplate _ticket = new(TicketId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue,
            100, 0, 1, ushort.MaxValue, new string('E', 64));

        public LocalItemTemplate? Get(uint template) => template == TicketId ? _ticket : null;
    }
}
