using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110GrowthAndCrystalCycleTests
{
    private static readonly string SampleHash = new('A', 64);
    private static readonly string ExperienceHash = new('E', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Growth contract (84) rules, +20% rounding, duel exclusion and clear-experience receipt JSON compatibility",
            GrowthContractRulesAndReceiptCompatibility);
        yield return ("Growth contract (84) adds +20% monster kill EXP and clear EXP with valid receipts and expiry-boundary replay",
            GrowthContractCombatAndSettlementFlow);
        yield return ("110CN crystal cycle (97) consumes crystal every 30s with 188B N14 delta, emits N66(97,0)+N889(FF) on depletion/expiry and runs in LocalDeathLifecycle",
            Client110CrystalCycle188BAndLifecycle);
    }

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        private long _stamp = 1;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _stamp;
        public override DateTimeOffset GetUtcNow() => start.AddMilliseconds(_stamp - 1);
        public void Advance(long ms) => _stamp += ms;
    }

    private sealed class EmptyQuestCatalog : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public ImmutableArray<LocalQuestDefinition> All => [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class FixedExperienceCatalog(uint ordinaryExp, uint bossExp, decimal clearMultiplier = 1m)
        : ILocalDungeonExperienceCatalog, ILocalDungeonClearExperienceCatalog
    {
        public string Hash => ExperienceHash;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier)
            => type >= 3 ? bossExp : ordinaryExp;
        public LocalDungeonClearExperienceRate ClearExperience => new(ExperienceHash, clearMultiplier);
    }

    private sealed class CrystalTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)
            => LocalCrystalContractRules.Crystals.Contains(id)
                ? new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, uint.MaxValue, 0, 1, 1, SampleHash)
                : null;
    }

    private sealed class EmptyLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    private sealed record SeedState(
        LocalAccountSnapshot Account,
        LocalAssetsSnapshot Assets,
        LocalDungeonState Run,
        LocalChannelState? Channel = null,
        LocalCrystalCycleClock? Clock = null) : SessionCommand;

    private sealed record SeedOutcome(SeedState Value) : IModuleOutcome
    {
        public string Status => "Seed";
        public ImmutableArray<IModuleState> StateChanges
        {
            get
            {
                var builder = ImmutableArray.CreateBuilder<IModuleState>();
                builder.Add(Value.Account);
                builder.Add(Value.Assets);
                builder.Add(Value.Run);
                builder.Add(Value.Channel ?? new LocalChannelState(LocalChannelKind.Town, true));
                if (Value.Clock is { } clock)
                    builder.Add(clock);
                return builder.ToImmutable();
            }
        }
    }

    private sealed class SeedWrapper : ICommandExecutor
    {
        public ICommandExecutor Inner { get; set; } = new FoundationExecutor();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedState seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed)))
                : Inner.ExecuteAsync(command, context, token);
    }

    private sealed class InMemoryStore(LocalAccountSnapshot account, LocalAssetsSnapshot assets) : ILocalEntryStore, ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = account;
        public LocalAssetsSnapshot Assets { get; private set; } = assets;

        public void Reset(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            Account = account;
            Assets = assets;
        }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
            => Task.FromResult(Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token)
            => throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, expected.Selected!, next);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, nextCharacter, next);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonDeathAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, nextCharacter, next);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, LocalBattlePassCombatProof proof, LocalPetGrowthPlan? petGrowth, CancellationToken token)
        {
            _ = proof.Events(expected, before, next);
            var prepared = BuildPrepared(expected, before, character, next);
            proof.ValidateMaterialized(prepared.ProposedAccount, before, prepared.ProposedAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(prepared);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalCycleAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCrystalCyclePlan plan, ILocalItemTemplates templates, CancellationToken token)
        {
            LocalCrystalCycleRules.ValidatePlan(expected, before, plan, templates);
            return PrepareCore(expected, before, expected.Selected!, plan.Assets);
        }

        private ValueTask<IPreparedLocalAssetsWrite> PrepareCore(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot planned)
            => ValueTask.FromResult<IPreparedLocalAssetsWrite>(BuildPrepared(expected, before, character, planned));

        private PreparedWrite BuildPrepared(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot planned)
        {
            long nextRevision = checked(before.Revision + 1);
            bool sharedChanged = !LocalItemRules.SameSharedAssets(before, planned);
            var materializedReceipts = planned.Receipts.ToImmutableDictionary(
                pair => pair.Key,
                pair => pair.Value.Revision == 0 ? pair.Value with { Revision = nextRevision } : pair.Value);
            var proposedAssets = planned with
            {
                Revision = nextRevision,
                AccountRevision = checked(before.AccountRevision + (sharedChanged ? 1 : 0)),
                Receipts = materializedReceipts
            };
            var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, character, proposedAssets);
            return new PreparedWrite(this, proposedAccount, proposedAssets);
        }

        private sealed class PreparedWrite(InMemoryStore store, LocalAccountSnapshot proposedAccount, LocalAssetsSnapshot proposedAssets)
            : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => proposedAccount;
            public LocalAssetsSnapshot ProposedAssets => proposedAssets;
            public void Commit()
            {
                store.Account = proposedAccount;
                store.Assets = proposedAssets;
            }
            public void Dispose() { }
        }
    }

    private static LocalCharacter CreateCharacter(ushort id = 3, byte level = 10, ulong exp = 0, byte crystalSelection = byte.MaxValue)
        => new(id, 0, "GrowthHero", 0, level, 0, 0,
            new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,
            38, 0, 0, 0, 0, 0, "")
        {
            Gameplay = new([], new(exp, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty, true)
            {
                CrystalContractSelection = crystalSelection
            }
        };

    private static LocalDungeonDeathCommand BuildDeathReport(ushort actor, ushort owner)
    {
        var body = new byte[74 + 14];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), owner);
        body[30] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31, 2), 0x0111);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33, 2), owner);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35, 8), 5000);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43, 2), 3);
        return new LocalDungeonDeathCommand(actor, owner, [.. body]);
    }

    private static LocalDungeonBossConfirmationCommand BuildBossConfirmation(ushort actor, ushort owner)
    {
        var body = new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), owner);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2, 2), actor);
        return new LocalDungeonBossConfirmationCommand(actor, owner, [.. body]);
    }

    private static LocalDungeonPlayResultCommand BuildPlayResult(byte rankPoint = 0)
    {
        var body = new byte[42];
        body[10] = rankPoint;
        return new LocalDungeonPlayResultCommand(rankPoint, [.. body]);
    }

    private static Task GrowthContractRulesAndReceiptCompatibility()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var character = CreateCharacter();
        var town = new LocalChannelState(LocalChannelKind.Town, true);
        var duel = new LocalChannelState(LocalChannelKind.FreeDuel, true);

        var inactive = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character);
        var active = inactive with { Premium = LocalAccountPremium.Empty with { GrowthExpiresAt = now.AddMinutes(30).ToUnixTimeSeconds() } };
        var expired = inactive with { Premium = LocalAccountPremium.Empty with { GrowthExpiresAt = now.ToUnixTimeSeconds() } };

        Check.True(!LocalDungeonCombatRules.HasGrowthContractBonus(inactive, town, now));
        Check.True(!LocalDungeonCombatRules.HasGrowthContractBonus(expired, town, now));
        Check.True(LocalDungeonCombatRules.HasGrowthContractBonus(active, town, now));
        Check.True(LocalDungeonCombatRules.HasGrowthContractBonus(active, null, now));
        Check.True(!LocalDungeonCombatRules.HasGrowthContractBonus(active, duel, now));

        Check.Equal(0u, LocalDungeonCombatRules.ApplyGrowthContractBonus(0));
        Check.Equal(30u, LocalDungeonCombatRules.ApplyGrowthContractBonus(25));
        Check.Equal(120u, LocalDungeonCombatRules.ApplyGrowthContractBonus(100));
        Check.Equal(121u, LocalDungeonCombatRules.ApplyGrowthContractBonus(101));
        Check.Equal(uint.MaxValue, LocalDungeonCombatRules.ApplyGrowthContractBonus(uint.MaxValue));

        var rate = new LocalDungeonClearExperienceRate(ExperienceHash, 1.25m);
        ImmutableArray<uint> totals = [20, 0, 0, 81];
        // Base: trunc(101 * 1.25) = 126; +20%: floor(126 * 120 / 100) = 151.
        Check.Equal(126u, LocalDungeonClearExperienceRules.Award(totals, rate, 0));
        Check.Equal(126u, LocalDungeonClearExperienceRules.Award(totals, rate, 0, null));
        Check.Equal(151u, LocalDungeonClearExperienceRules.Award(totals, rate, 0, LocalDungeonCombatRules.GrowthContractBonusPercent));
        Check.Equal(4u, LocalDungeonClearExperienceRules.Award(totals, rate, ulong.MaxValue - 4, LocalDungeonCombatRules.GrowthContractBonusPercent));
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Award(totals, rate, 0, 0));
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Award(totals, rate, 0, 50));

        // JSON byte-level compatibility when GrowthBonusPercent is omitted (null).
        var baseProof = new LocalDungeonClearExperienceProof(LocalDungeonClearExperienceRules.Policy, rate, 100, 226);
        string baseJson = JsonSerializer.Serialize(baseProof);
        Check.True(!baseJson.Contains("GrowthBonusPercent", StringComparison.Ordinal),
            "Legacy clear experience proof JSON must omit GrowthBonusPercent when null");

        var boostedProof = new LocalDungeonClearExperienceProof(LocalDungeonClearExperienceRules.Policy, rate, 100, 251)
        {
            GrowthBonusPercent = LocalDungeonCombatRules.GrowthContractBonusPercent
        };
        string boostedJson = JsonSerializer.Serialize(boostedProof);
        Check.True(boostedJson.Contains("\"GrowthBonusPercent\":20", StringComparison.Ordinal),
            "Boosted clear experience proof JSON must record GrowthBonusPercent=20");

        var room = new LocalDungeonRoom(0, 0, 100, [new(1001, 10, 3, true)]);
        var run = new LocalDungeonState(active.OwnerGuid, 1, character.Id, LocalDungeonPhase.Ready, 0, [],
            new(10, 1, 0, 0, 0, room) { ResourceHash = SampleHash, Rooms = [room] });

        var validBoostedResult = new LocalDungeonSettlementReceiptResult(1000, 0, totals, ClearExperienceAward: 151)
        {
            ClearExperience = boostedProof
        };
        LocalDungeonClearExperienceRules.Validate(validBoostedResult, run);

        // Tampering with GrowthBonusPercent or ClearExperienceAward must fail validation.
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Validate(
            validBoostedResult with { ClearExperience = boostedProof with { GrowthBonusPercent = null } }, run));
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Validate(
            validBoostedResult with { ClearExperience = boostedProof with { GrowthBonusPercent = 50 } }, run));
        Check.Throws<InvalidDataException>(() => LocalDungeonClearExperienceRules.Validate(
            validBoostedResult with { ClearExperienceAward = 126 }, run));

        return Task.CompletedTask;
    }

    private static async Task<(uint OrdinaryExp, uint BossExp, uint ClearExp, LocalDungeonSettlementReceiptResult Receipt, LocalDungeonCombatOutcome ReplayAfterExpiry, LocalDungeonSettlementOutcome SettleReplayAfterExpiry)>
        RunCombatAndSettlementScenarioAsync(long growthExpiresAt, LocalChannelKind channelKind, long advanceBeforeReplayMs = 0)
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var time = new FakeTime(start);
        var experience = new FixedExperienceCatalog(ordinaryExp: 100, bossExp: 250, clearMultiplier: 1m);
        var progression = new LocalGameplayRulesTests.ProgressionCatalog();
        var quests = new EmptyQuestCatalog();

        var wrapper = new SeedWrapper();
        await using var session = new GameSession(16, wrapper);
        var ownerId = session.Id;
        var character = CreateCharacter(id: 3, level: 10, exp: 1000);
        var premium = LocalAccountPremium.Empty with { GrowthExpiresAt = growthExpiresAt };
        var account = new LocalAccountSnapshot("local", ownerId, 1, LocalEntryPhase.TownReady, [character], character)
        {
            Premium = premium
        };
        var assets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []) { Premium = premium };
        var store = new InMemoryStore(account, assets);

        var room = new LocalDungeonRoom(0, 0, 100,
        [
            new LocalDungeonMonster(1001, 10, 0, true),
            new LocalDungeonMonster(1002, 10, 3, true)
        ]);
        var definition = new LocalDungeonDefinition(10, 1, 0, 0, 0, room)
        {
            ResourceHash = SampleHash,
            Rooms = [room]
        };
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 0, [], definition)
        {
            RunId = Guid.NewGuid(),
            RewardLevel = 10,
            ActorFirst = 402,
            Room = room,
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };

        ICommandExecutor chain = new FoundationExecutor();
        chain = new LocalDungeonCombatExecutor(store, quests, progression, experience, chain, enabled: true, timeProvider: time);
        chain = new LocalDungeonSettlementExecutor(store, store, chain, timeProvider: time, clearExperience: experience, progression: progression);
        wrapper.Inner = chain;
        await session.SubmitAsync(new SeedState(account, assets, run, new LocalChannelState(channelKind, true)));

        var kill1Report = BuildDeathReport(402, character.Id);
        var kill1 = (LocalDungeonCombatOutcome)(await session.SubmitAsync(kill1Report)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted, kill1.Result);

        var kill2Report = BuildDeathReport(403, character.Id);
        var kill2 = (LocalDungeonCombatOutcome)(await session.SubmitAsync(kill2Report)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted, kill2.Result);
        Check.True(kill2.Run.DungeonCleared);

        // Validate committed death receipts directly via ReadCommittedDeath.
        var currentAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var currentAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var currentRun = session.Snapshot.Get<LocalDungeonState>()!;
        var committed1 = LocalDungeonCombatRules.ReadCommittedDeath(currentAccount, currentAssets, currentRun, room, 402);
        var committed2 = LocalDungeonCombatRules.ReadCommittedDeath(currentAccount, currentAssets, currentRun, room, 403);
        Check.Equal(kill1.ExperienceAward, committed1.ExperienceAward);
        Check.Equal(kill2.ExperienceAward, committed2.ExperienceAward);

        // Enter settlement & settle clear experience.
        var bossAck = (LocalDungeonSettlementOutcome)(await session.SubmitAsync(BuildBossConfirmation(403, character.Id))).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Entered, bossAck.Result);

        var play = BuildPlayResult(rankPoint: 0);
        var settled = (LocalDungeonSettlementOutcome)(await session.SubmitAsync(play)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Completed, settled.Result);
        Check.True(settled.Receipt is not null);

        var afterAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var afterAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var entry = LocalDungeonSettlementRules.ReadEntry(afterAccount, afterAssets, currentRun);
        var persistedResult = LocalDungeonSettlementRules.ReadResult(afterAssets, currentRun, entry);
        LocalDungeonClearExperienceRules.Validate(persistedResult, currentRun);

        // Advance time (e.g. past growth contract expiry) and verify replay stability.
        if (advanceBeforeReplayMs > 0)
            time.Advance(advanceBeforeReplayMs);

        var settleReplay = (LocalDungeonSettlementOutcome)(await session.SubmitAsync(play)).Outcome!;

        // Replay death report directly against combat executor (simulating late duplicate after contract expiry).
        var combatOnly = new LocalDungeonCombatExecutor(store, quests, progression, experience, new FoundationExecutor(), enabled: true, timeProvider: time);
        var combatReplaySnapshot = session.Snapshot with
        {
            Modules = (session.Snapshot.Modules ?? ImmutableDictionary<Type, IModuleState>.Empty).Remove(typeof(LocalDungeonSettlementState))
        };
        var combatReplayEffect = await combatOnly.ExecuteAsync(kill1Report, new CommandContext(session.Id, combatReplaySnapshot), CancellationToken.None);
        var combatReplay = (LocalDungeonCombatOutcome)combatReplayEffect.Outcome!;

        return (kill1.ExperienceAward, kill2.ExperienceAward, settled.Receipt!.ClearExperienceAward, persistedResult, combatReplay, settleReplay);
    }

    private static async Task GrowthContractCombatAndSettlementFlow()
    {
        long startUnix = 1_800_000_000L;

        // 1) Active growth contract (84): +20% kill EXP (100->120, 250->300) and +20% clear EXP ((120+300)*1.0*1.2 = 504).
        var active = await RunCombatAndSettlementScenarioAsync(
            growthExpiresAt: startUnix + 60,
            channelKind: LocalChannelKind.Town,
            advanceBeforeReplayMs: 120_000);
        Check.Equal(120u, active.OrdinaryExp);
        Check.Equal(300u, active.BossExp);
        Check.Equal(504u, active.ClearExp);
        Check.Equal((byte?)LocalDungeonCombatRules.GrowthContractBonusPercent, active.Receipt.ClearExperience!.GrowthBonusPercent);
        Check.Equal(1000UL + 120UL + 300UL + 504UL, active.Receipt.ClearExperience.After);
        Check.Equal(LocalDungeonCombatStatus.Replay, active.ReplayAfterExpiry.Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay, active.SettleReplayAfterExpiry.Result);

        // 2) Inactive growth contract: baseline EXP (100, 250, clear=350) and null GrowthBonusPercent omitted from JSON.
        var inactive = await RunCombatAndSettlementScenarioAsync(
            growthExpiresAt: 0,
            channelKind: LocalChannelKind.Town);
        Check.Equal(100u, inactive.OrdinaryExp);
        Check.Equal(250u, inactive.BossExp);
        Check.Equal(350u, inactive.ClearExp);
        Check.True(inactive.Receipt.ClearExperience!.GrowthBonusPercent is null);
        Check.True(!JsonSerializer.Serialize(inactive.Receipt).Contains("GrowthBonusPercent", StringComparison.Ordinal),
            "Inactive growth contract receipt must remain byte-compatible without GrowthBonusPercent");

        // 3) Expired growth contract: identical to baseline.
        var expired = await RunCombatAndSettlementScenarioAsync(
            growthExpiresAt: startUnix,
            channelKind: LocalChannelKind.Town);
        Check.Equal(100u, expired.OrdinaryExp);
        Check.Equal(250u, expired.BossExp);
        Check.Equal(350u, expired.ClearExp);
        Check.True(expired.Receipt.ClearExperience!.GrowthBonusPercent is null);

        // 4) Duel channel with active growth contract: no bonus applied.
        var duel = await RunCombatAndSettlementScenarioAsync(
            growthExpiresAt: startUnix + 3600,
            channelKind: LocalChannelKind.FreeDuel);
        Check.Equal(100u, duel.OrdinaryExp);
        Check.Equal(250u, duel.BossExp);
        Check.Equal(350u, duel.ClearExp);
        Check.True(duel.Receipt.ClearExperience!.GrowthBonusPercent is null);
    }

    private static async Task Client110CrystalCycle188BAndLifecycle()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var time = new FakeTime(start);
        var items = new CrystalTemplates();
        var wrapper = new SeedWrapper();
        await using var session = new GameSession(16, wrapper);
        var ownerId = session.Id;
        var character = CreateCharacter(id: 3, level: 22, exp: 0, crystalSelection: 0);
        var premium = LocalAccountPremium.Empty with { CrystalExpiresAt = start.AddHours(1).ToUnixTimeSeconds() };
        var account = new LocalAccountSnapshot("local", ownerId, 1, LocalEntryPhase.TownReady, [character], character)
        {
            Premium = premium
        };
        var initialAssets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []) { Premium = premium };
        initialAssets = LocalAssetsRules.PlanGrant(account, initialAssets,
            new LocalAssetGrant(items.Get(3033)!, 2, new(0, 0)));
        initialAssets = LocalItemRules.WithItems(initialAssets,
            LocalItemRules.All(initialAssets).Select(row => row with { InstanceId = Guid.NewGuid() }));

        var room = new LocalDungeonRoom(0, 0, 100, []);
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 0, [],
            new(10, 1, 0, 0, 0, room) { ResourceHash = SampleHash })
        {
            RunId = Guid.NewGuid(),
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
        };

        var store = new InMemoryStore(account, initialAssets);
        wrapper.Inner = new LocalCrystalCycleExecutor(store, items, new FoundationExecutor(), time);
        await session.SubmitAsync(new SeedState(account, initialAssets, run));

        var frames = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        // 1) Start cycle -> no frame yet.
        var started = await LocalCrystalCycleModule.AdvanceAsync(context, time);
        Check.Equal("Started", started!.Status);
        Check.Equal(0, frames.Count);

        // 2) Before 30s -> no tick.
        time.Advance(29_999);
        Check.True(await LocalCrystalCycleModule.AdvanceAsync(context, time) is null);
        Check.Equal(0, frames.Count);

        // 3) At 30s -> consume 1 crystal (2 -> 1), emit 188B N14 (3 + 188 = 191B, NOT 100-cap 156B), no N66/N889.
        time.Advance(1);
        var consumed1 = await LocalCrystalCycleModule.AdvanceAsync(context, time);
        Check.Equal("Consumed", consumed1!.Status);
        Check.Equal(1, frames.Count);
        Check.Equal((byte)0, frames[0].Class);
        Check.Equal((ushort)14, frames[0].Opcode);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, frames[0].Body.Length); // 191B
        Check.Bytes(new PacketWriter().U8(0).U16(1).U16(363).U32(3033).U32(1).Bytes(), frames[0].Body[..13]);
        Check.True(frames[0].Body[(3 + Client110AssetsPackets.LegacyItemRowBytes)..].All(b => b == 0),
            "110CN 188B crystal N14 row must zero-fill trailing 35 extension bytes");
        Check.Equal(1u, session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(r => r.Template.TemplateId == 3033).Count);

        // 4) Next 30s -> consume last crystal (1 -> 0), emit 188B N14 delete sentinel (191B) + N66(97,0) + N889(0xFF).
        Check.Equal("Started", (await LocalCrystalCycleModule.AdvanceAsync(context, time))!.Status);
        time.Advance(30_000);
        var consumed2 = await LocalCrystalCycleModule.AdvanceAsync(context, time);
        Check.Equal("Consumed", consumed2!.Status);
        Check.Equal(4, frames.Count);

        var deleteN14 = frames[1];
        Check.Equal((ushort)14, deleteN14.Opcode);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, deleteN14.Body.Length); // 191B
        Check.Bytes(new PacketWriter().U8(0).U16(1).U16(363).U32(uint.MaxValue).Bytes(), deleteN14.Body[..9]);
        Check.True(!session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Any(r => r.Template.TemplateId == 3033));

        Check.Equal((ushort)66, frames[2].Opcode);
        Check.Bytes(LocalPremiumPackets.Status(LocalPremiumRules.Crystal, 0), frames[2].Body);
        Check.Equal((ushort)889, frames[3].Opcode);
        Check.Bytes(LocalCrystalContractPackets.Selection(byte.MaxValue), frames[3].Body);

        // 5) Contract expiry while crystals remain -> emit N66(97,0) + N889(0xFF).
        var latestAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var replenished = LocalAssetsRules.PlanGrant(latestAccount,
            session.Snapshot.Get<LocalAssetsSnapshot>()!,
            new LocalAssetGrant(items.Get(3033)!, 5, new(0, 0)));
        replenished = LocalItemRules.WithItems(replenished,
            LocalItemRules.All(replenished).Select(row => row with { InstanceId = Guid.NewGuid() }));
        store.Reset(latestAccount, replenished);
        await session.SubmitAsync(new SeedState(latestAccount, replenished, run));
        Check.Equal("Started", (await LocalCrystalCycleModule.AdvanceAsync(context, time))!.Status);
        frames.Clear();
        time.Advance(3_600_000);
        var expired = await LocalCrystalCycleModule.AdvanceAsync(context, time);
        Check.Equal("Stopped", expired!.Status);
        Check.Equal(2, frames.Count);
        Check.Equal((ushort)66, frames[0].Opcode);
        Check.Bytes(LocalPremiumPackets.Status(LocalPremiumRules.Crystal, 0), frames[0].Body);
        Check.Equal((ushort)889, frames[1].Opcode);
        Check.Bytes(LocalCrystalContractPackets.Selection(byte.MaxValue), frames[1].Body);

        // 6) Verify LocalDeathLifecycle drives crystal cycle even when Client110Bridge == true.
        var lifecycleTime = new FakeTime(start);
        var lifecycleWrapper = new SeedWrapper();
        await using var lifecycleSession = new GameSession(16, lifecycleWrapper);
        var lifecycleOwnerId = lifecycleSession.Id;
        var lifecycleAccount = new LocalAccountSnapshot("local", lifecycleOwnerId, 1, LocalEntryPhase.TownReady, [character], character)
        {
            Premium = LocalAccountPremium.Empty with { CrystalExpiresAt = start.AddHours(1).ToUnixTimeSeconds() }
        };
        var lifecycleAssets = LocalAssetsRules.PlanGrant(lifecycleAccount,
            new LocalAssetsSnapshot(lifecycleOwnerId, 1, character.Id, character.Revision, []) { Premium = lifecycleAccount.Premium },
            new LocalAssetGrant(items.Get(3033)!, 2, new(0, 0)));
        lifecycleAssets = LocalItemRules.WithItems(lifecycleAssets,
            LocalItemRules.All(lifecycleAssets).Select(row => row with { InstanceId = Guid.NewGuid() }));
        var lifecycleRun = new LocalDungeonState(lifecycleOwnerId, 1, character.Id, LocalDungeonPhase.Ready, 0, [],
            new(10, 1, 0, 0, 0, room) { ResourceHash = SampleHash })
        {
            RunId = Guid.NewGuid(),
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
        };
        var lifecycleStore = new InMemoryStore(lifecycleAccount, lifecycleAssets);
        lifecycleWrapper.Inner = new LocalCrystalCycleExecutor(lifecycleStore, items, new FoundationExecutor(), lifecycleTime);
        await lifecycleSession.SubmitAsync(new SeedState(lifecycleAccount, lifecycleAssets, lifecycleRun));
        var lifecycleFrames = new ConcurrentQueue<WirePacket>();
        var lifecycleContext = new RouteContext(lifecycleSession, (raw, _) =>
        {
            lifecycleFrames.Enqueue(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        var lifecycle = new LocalDeathLifecycle(new EmptyLifecycle(), timeProvider: lifecycleTime);
        await lifecycle.OpenedAsync(TransportKind.Game, lifecycleContext, CancellationToken.None);
        try
        {
            for (int attempt = 0; attempt < 40 && lifecycleSession.Snapshot.Get<LocalCrystalCycleClock>()?.Active != true; attempt++)
                await Task.Delay(25);
            Check.True(lifecycleSession.Snapshot.Get<LocalCrystalCycleClock>()?.Active == true,
                "110CN LocalDeathLifecycle must start crystal cycle clock");
            lifecycleTime.Advance(30_000);
            for (int attempt = 0; attempt < 40 && lifecycleFrames.IsEmpty; attempt++)
                await Task.Delay(25);
            Check.Equal(1, lifecycleFrames.Count);
            Check.True(lifecycleFrames.TryDequeue(out var lifecycleN14));
            Check.Equal((ushort)14, lifecycleN14!.Opcode);
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, lifecycleN14.Body.Length);
        }
        finally
        {
            await lifecycle.ClosedAsync(TransportKind.Game, lifecycleSession);
        }
    }
}
