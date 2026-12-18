using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record Client110NightmareRewardGrant(uint TemplateId, uint Count);

public sealed record Client110NightmareBuffCardConfig(
    sbyte Index,
    int CardType,
    ImmutableArray<int> AppendageIds,
    int Probability);

public sealed record Client110NightmareRankRewardConfig(
    short Rank,
    int MinScore,
    int RewardGrowthPoint);

public sealed record Client110NightmareBookMissionConfig(
    ushort Id,
    string MissionType,
    int Goal,
    string ResetType,
    bool IsRepeat,
    Client110NightmareRewardGrant Reward,
    int ExpReward,
    int Condition0 = 0,
    int Condition1 = 0);

public sealed record Client110NightmareBookExpRewardConfig(
    ushort Step,
    int GoalExp,
    Client110NightmareRewardGrant Reward);

public sealed record Client110NightmareCloisterCatalogData(
    ImmutableArray<uint> WeeklyDungeonIds,
    int MaxClearFloorCount,
    int WeeklyGrowthPointLimit,
    int ClearStageBonusPoint,
    int CounterRateBonusPoint,
    int TimeBonusPoint,
    int DungeonTimeoutSeconds,
    ImmutableDictionary<sbyte, Client110NightmareBuffCardConfig> BuffCards,
    ImmutableArray<int> GrowthRequiredPoints,
    ImmutableArray<Client110NightmareRankRewardConfig> RankRewards,
    int MaxCardCount,
    ushort MaxStepLevel,
    ImmutableArray<int> StepLevelUpExp,
    ImmutableArray<Client110NightmareBookMissionConfig> BookMissions,
    ImmutableArray<Client110NightmareBookExpRewardConfig> BookExpRewards,
    ImmutableDictionary<uint, LocalItemTemplate> RewardTemplates)
{
    public const int EventId = 2692;
    public const uint TownId = 181;
    public const uint CurrencyItemId = 490031417;

    public static Client110NightmareCloisterCatalogData Empty { get; } = new(
        [],
        16,
        120,
        1000,
        10,
        10,
        600,
        ImmutableDictionary<sbyte, Client110NightmareBuffCardConfig>.Empty,
        [],
        [],
        32,
        10,
        [],
        [],
        [],
        ImmutableDictionary<uint, LocalItemTemplate>.Empty);

    public bool IsEnabled => !WeeklyDungeonIds.IsDefaultOrEmpty;

    /// <summary>
    /// PVF [max clear dungeon count] = 16 包含准备房，110CN DNF.exe 0x140440cb7 与 0x1404497b1
    /// 均以 MaxClearFloorCount - 1 (=15) 作为全通层数。
    /// </summary>
    public int EffectiveMaxClearFloor => Math.Max(1, MaxClearFloorCount - 1);

    public int MaxGrowthSlotPoints
    {
        get
        {
            if (GrowthRequiredPoints.IsDefaultOrEmpty) return 320;
            int sum = 0;
            foreach (int p in GrowthRequiredPoints)
            {
                if (p > 0) sum += p;
            }
            return sum > 0 ? sum : 320;
        }
    }

    /// <summary>
    /// 按 nightmarecloister.cos 原权重无放回抽取 9 张肉鸽候选增益卡（第 4/9/14 层各 3 张），
    /// 排除无 appendage 的特殊卡（如卡 18 appendage=-1），保证每张候选卡在客户端均挂载真实增益。
    /// </summary>
    public sbyte[] DrawOfferBuffCards(Random? rng = null)
    {
        var offers = new sbyte[9];
        if (BuffCards is null || BuffCards.Count == 0)
            return offers;

        var pool = new List<Client110NightmareBuffCardConfig>(BuffCards.Count);
        foreach (var kv in BuffCards.OrderBy(k => k.Key))
        {
            var card = kv.Value;
            if (card.Index > 0 && !card.AppendageIds.IsDefaultOrEmpty)
                pool.Add(card);
        }
        if (pool.Count == 0)
        {
            foreach (var kv in BuffCards.OrderBy(k => k.Key))
            {
                if (kv.Value.Index > 0) pool.Add(kv.Value);
            }
        }
        if (pool.Count == 0)
            return offers;

        var random = rng ?? Random.Shared;
        int drawCount = Math.Min(9, pool.Count);
        for (int i = 0; i < drawCount; i++)
        {
            long totalWeight = 0;
            foreach (var c in pool)
                totalWeight += Math.Max(1, c.Probability);

            long roll = random.NextInt64(totalWeight);
            int picked = pool.Count - 1;
            long acc = 0;
            for (int j = 0; j < pool.Count; j++)
            {
                acc += Math.Max(1, pool[j].Probability);
                if (roll < acc)
                {
                    picked = j;
                    break;
                }
            }
            offers[i] = pool[picked].Index;
            pool.RemoveAt(picked);
        }

        // 若测试配置表不足 9 张，按已抽结果循环补齐，避免客户端出现 0 号空卡
        for (int i = drawCount; i < 9 && drawCount > 0; i++)
            offers[i] = offers[i % drawCount];

        return offers;
    }

    public bool IsNightmareDungeon(uint dungeonId)
        => !WeeklyDungeonIds.IsDefaultOrEmpty && WeeklyDungeonIds.Contains(dungeonId);

    public uint GetWeeklyDungeonId(int weekIndex1Based)
    {
        if (WeeklyDungeonIds.IsDefaultOrEmpty) return 0;
        int idx = ((weekIndex1Based - 1) % WeeklyDungeonIds.Length + WeeklyDungeonIds.Length) % WeeklyDungeonIds.Length;
        return WeeklyDungeonIds[idx];
    }

    public LocalItemTemplate? GetRewardTemplate(uint templateId)
        => RewardTemplates is not null && RewardTemplates.TryGetValue(templateId, out var tpl) ? tpl : null;

    public Client110NightmareBookMissionConfig? FindMission(int missionId)
    {
        if (BookMissions.IsDefaultOrEmpty) return null;
        foreach (var m in BookMissions)
        {
            if (m.Id == missionId) return m;
        }
        return null;
    }

    public int GetStepRequiredExp(ushort step)
    {
        int idx = Math.Clamp(step - 1, 0, Math.Max(0, StepLevelUpExp.Length - 1));
        return !StepLevelUpExp.IsDefaultOrEmpty && idx < StepLevelUpExp.Length && StepLevelUpExp[idx] > 0
            ? StepLevelUpExp[idx]
            : 1500;
    }
}

public sealed record Client110NightmareMissionProgressRecord(
    ushort MissionId,
    int Progress = 0,
    bool IsCompleted = false,
    bool IsRewarded = false);

public sealed record Client110NightmareCloisterState(
    long DailyCycleId = 0,
    long WeeklyCycleId = 0,
    int WeekRotationIndex = 1,
    int WeeklyGrowthEarned = 0,
    int TotalGrowthPoints = 0,
    ImmutableArray<int> GrowthSlotPoints = default,
    short BestRank = 0,
    int BestFloor = 0,
    int BestElapsedSeconds = 0,
    ushort BestCounterRatePermille = 0,
    int BestScore = 0,
    uint BookCardBitmask = 0,
    ushort BookStep = 1,
    int BookExp = 0,
    ImmutableArray<string> ClaimedExpRewardKeys = default,
    ImmutableDictionary<string, Client110NightmareMissionProgressRecord>? BookMissions = null,
    long OperationSequence = 0)
{
    public const int GrowthSlotCount = 7;

    public static Client110NightmareCloisterState Empty { get; } = new(
        0,
        0,
        1,
        0,
        0,
        [0, 0, 0, 0, 0, 0, 0],
        0,
        0,
        0,
        0,
        0,
        0,
        1,
        0,
        [],
        ImmutableDictionary<string, Client110NightmareMissionProgressRecord>.Empty,
        0);

    public Client110NightmareCloisterState Normalize()
    {
        int[] slots = new int[GrowthSlotCount];
        if (!GrowthSlotPoints.IsDefault)
        {
            for (int i = 0; i < Math.Min(GrowthSlotCount, GrowthSlotPoints.Length); i++)
                slots[i] = Math.Max(0, GrowthSlotPoints[i]);
        }
        return this with
        {
            WeekRotationIndex = WeekRotationIndex <= 0 ? 1 : WeekRotationIndex,
            WeeklyGrowthEarned = Math.Max(0, WeeklyGrowthEarned),
            TotalGrowthPoints = Math.Max(0, TotalGrowthPoints),
            GrowthSlotPoints = [.. slots],
            BookStep = BookStep == 0 ? (ushort)1 : BookStep,
            BookExp = Math.Max(0, BookExp),
            ClaimedExpRewardKeys = ClaimedExpRewardKeys.IsDefault ? [] : ClaimedExpRewardKeys,
            BookMissions = BookMissions ?? ImmutableDictionary<string, Client110NightmareMissionProgressRecord>.Empty
        };
    }

    public int AllocatedGrowthPoints
    {
        get
        {
            if (GrowthSlotPoints.IsDefault) return 0;
            int sum = 0;
            for (int i = 0; i < Math.Min(GrowthSlotCount, GrowthSlotPoints.Length); i++)
                sum += Math.Max(0, GrowthSlotPoints[i]);
            return sum;
        }
    }

    public int RemainingGrowthPoints => Math.Max(0, TotalGrowthPoints - AllocatedGrowthPoints);

    public Client110NightmareMissionProgressRecord GetMission(ushort missionId)
    {
        string key = missionId.ToString(CultureInfo.InvariantCulture);
        if (BookMissions is not null && BookMissions.TryGetValue(key, out var rec))
            return rec;
        return new Client110NightmareMissionProgressRecord(missionId);
    }
}

public sealed class Client110NightmareRunSession
{
    public uint DungeonId { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public sbyte[] OfferCards { get; init; } = new sbyte[9];
    public List<sbyte> SelectedBuffCards { get; } = new(3);
    public bool CompletedOrFailed { get; set; }
}

/// <summary>跟踪每个账号当前进行中的噩梦回廊局内挑战上下文（内存态，进图重置、退图/结算清理）。</summary>
public sealed class Client110NightmareCloisterRunRegistry
{
    private readonly ConcurrentDictionary<string, Client110NightmareRunSession> _runs = new(StringComparer.OrdinalIgnoreCase);

    public Client110NightmareRunSession StartRun(string account, uint dungeonId, DateTimeOffset now, sbyte[]? offerCards = null)
    {
        var normalizedOffers = new sbyte[9];
        if (offerCards is not null)
        {
            Array.Copy(offerCards, normalizedOffers, Math.Min(9, offerCards.Length));
        }
        var session = new Client110NightmareRunSession
        {
            DungeonId = dungeonId,
            StartedAt = now,
            OfferCards = normalizedOffers
        };
        _runs[account] = session;
        return session;
    }

    public Client110NightmareRunSession? GetRun(string account)
        => _runs.TryGetValue(account, out var run) && !run.CompletedOrFailed ? run : null;

    /// <summary>原子标记当前局已进入结算/撤退，防止重复点击 C2094 或 C2094/C2095 竞态重复发奖。</summary>
    public bool TryBeginSettlement(string account, uint activeNightmareDungeonId, DateTimeOffset now, out Client110NightmareRunSession? run)
    {
        if (_runs.TryGetValue(account, out var existing))
        {
            if (existing.CompletedOrFailed)
            {
                run = null;
                return false;
            }
            existing.CompletedOrFailed = true;
            run = existing;
            return true;
        }
        if (activeNightmareDungeonId != 0u)
        {
            var fallback = new Client110NightmareRunSession
            {
                DungeonId = activeNightmareDungeonId,
                StartedAt = now.AddSeconds(-30),
                CompletedOrFailed = true
            };
            _runs[account] = fallback;
            run = fallback;
            return true;
        }
        run = null;
        return false;
    }

    public void EndRun(string account)
    {
        if (_runs.TryGetValue(account, out var run))
            run.CompletedOrFailed = true;
    }
}

public enum Client110NightmareOperation : byte
{
    Sync = 0,
    EnterTown181 = 1,
    SelectBuff = 2,
    FinishResult = 3,
    UpdateGrowthPoints = 4,
    ClaimBookMission = 5
}

public sealed record Client110NightmareCloisterCommand(
    ushort Sequence,
    Client110NightmareOperation Operation,
    sbyte BuffCardIndex = 0,
    ushort CounterRatePermille = 0,
    int CounterSuccessCount = 0,
    int CounterTotalCount = 0,
    ushort ClearFloor = 0,
    int ElapsedSeconds = 0,
    int GrowthAction = 0,
    int[]? GrowthSlots = null,
    int MissionId = -1) : SessionCommand;

public sealed record Client110NightmareResultSummary(
    short Rank,
    int ClearFloor,
    int ElapsedSeconds,
    ushort CounterRatePermille,
    int BreakCount,
    int Score,
    int GainedGrowthPoint,
    bool IsNewRecord);

public sealed record Client110NightmareCloisterPlan(
    Client110NightmareCloisterCommand Request,
    Client110NightmareCloisterState Previous,
    Client110NightmareCloisterState Next,
    LocalCharacter? Character,
    LocalAssetsSnapshot? Assets,
    long CommittedAtUnixSeconds,
    bool AssetsChanged,
    bool MailDelivered,
    Client110NightmareResultSummary? ResultSummary = null,
    int AckValue0 = 0);

public sealed record Client110NightmareCloisterOutcome(
    bool Accepted,
    Client110NightmareCloisterState State,
    string Reason = "",
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null,
    bool AssetsChanged = false,
    bool MailDelivered = false,
    Client110NightmareResultSummary? ResultSummary = null,
    int AckValue0 = 0) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null && (AssetsChanged || MailDelivered)
        ? [Account, Assets]
        : [];
}

public interface IClient110NightmareCloisterStore
{
    Task<Client110NightmareCloisterState?> ReadClient110NightmareCloisterAsync(
        LocalAccountSnapshot account,
        CancellationToken token);

    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110NightmareCloisterAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110NightmareCloisterPlan plan,
        CancellationToken token);
}

public static class Client110NightmareCloisterRules
{
    private const string MailSender = "收录噩梦之书";
    private static readonly TimeSpan CnUtcOffset = TimeSpan.FromHours(8);
    // 2023-09-21 06:00:00 +08:00 (Thursday) — 原版噩梦回廊上线首个周四刷新点
    private static readonly DateTimeOffset WeeklyAnchor = new(2023, 9, 21, 6, 0, 0, CnUtcOffset);

    public static long ComputeDailyCycleId(DateTimeOffset now)
    {
        var shifted = now.ToOffset(CnUtcOffset).AddHours(-6);
        return shifted.Year * 10000L + shifted.Month * 100L + shifted.Day;
    }

    public static long ComputeWeeklyCycleId(DateTimeOffset now)
    {
        double days = (now - WeeklyAnchor).TotalDays;
        return (long)Math.Floor(days / 7.0);
    }

    public static int ComputeWeekRotationIndex(long weeklyCycleId, int weekCount)
    {
        if (weekCount <= 0) return 1;
        long m = ((weeklyCycleId % weekCount) + weekCount) % weekCount;
        return (int)m + 1;
    }

    public static Client110NightmareCloisterState ApplyPeriodicResets(
        Client110NightmareCloisterState raw,
        Client110NightmareCloisterCatalogData catalog,
        DateTimeOffset now)
    {
        var state = raw.Normalize();
        long dailyId = ComputeDailyCycleId(now);
        long weeklyId = ComputeWeeklyCycleId(now);
        int weekCount = Math.Max(1, catalog.WeeklyDungeonIds.IsDefault ? 9 : catalog.WeeklyDungeonIds.Length);
        int rotIndex = ComputeWeekRotationIndex(weeklyId, weekCount);

        bool dailyChanged = state.DailyCycleId != dailyId;
        bool weeklyChanged = state.WeeklyCycleId != weeklyId;
        if (!dailyChanged && !weeklyChanged && state.WeekRotationIndex == rotIndex)
            return state;

        var missions = state.BookMissions!.ToBuilder();
        if (!catalog.BookMissions.IsDefaultOrEmpty)
        {
            foreach (var cfg in catalog.BookMissions)
            {
                string key = cfg.Id.ToString(CultureInfo.InvariantCulture);
                if (dailyChanged && cfg.ResetType.Equals("Daily", StringComparison.OrdinalIgnoreCase))
                {
                    missions[key] = new Client110NightmareMissionProgressRecord(cfg.Id);
                }
                else if (weeklyChanged && cfg.ResetType.Equals("Weekly", StringComparison.OrdinalIgnoreCase))
                {
                    missions[key] = new Client110NightmareMissionProgressRecord(cfg.Id);
                }
            }
        }

        return state with
        {
            DailyCycleId = dailyId,
            WeeklyCycleId = weeklyId,
            WeekRotationIndex = rotIndex,
            WeeklyGrowthEarned = weeklyChanged ? 0 : state.WeeklyGrowthEarned,
            BookMissions = missions.ToImmutable()
        };
    }

    public static bool SameState(Client110NightmareCloisterState a, Client110NightmareCloisterState b)
    {
        var x = a.Normalize();
        var y = b.Normalize();
        return x.OperationSequence == y.OperationSequence
            && x.DailyCycleId == y.DailyCycleId
            && x.WeeklyCycleId == y.WeeklyCycleId
            && x.TotalGrowthPoints == y.TotalGrowthPoints
            && x.WeeklyGrowthEarned == y.WeeklyGrowthEarned
            && x.BookCardBitmask == y.BookCardBitmask
            && x.BookStep == y.BookStep
            && x.BookExp == y.BookExp;
    }

    public static (Client110NightmareCloisterPlan? Plan, string Error) Plan(
        Client110NightmareCloisterCommand request,
        LocalAccountSnapshot account,
        LocalAssetsSnapshot? before,
        Client110NightmareCloisterState currentRaw,
        Client110NightmareCloisterCatalogData catalog,
        ILocalItemTemplates? fallbackTemplates,
        DateTimeOffset now)
    {
        var previous = currentRaw.Normalize();
        var state = ApplyPeriodicResets(previous, catalog, now);
        long nowSec = now.ToUnixTimeSeconds();
        var nextCharacter = account.Selected;
        var nextAssets = before;
        bool assetsChanged = false;
        bool mailDelivered = false;
        Client110NightmareResultSummary? summary = null;
        int ackValue0 = 0;
        var pendingRewards = new List<(Client110NightmareRewardGrant Grant, string MailTitle, string MailBody, string KeySuffix)>();

        switch (request.Operation)
        {
            case Client110NightmareOperation.Sync:
                break;

            case Client110NightmareOperation.EnterTown181:
                state = AdvanceMissions(state, catalog, m =>
                    m.MissionType.Equals("Move Regional", StringComparison.OrdinalIgnoreCase)
                    && (m.Condition0 == 0 || m.Condition0 == Client110NightmareCloisterCatalogData.TownId), 1);
                break;

            case Client110NightmareOperation.SelectBuff:
                if (catalog.BuffCards.Count > 0 && !catalog.BuffCards.ContainsKey(request.BuffCardIndex))
                    return (null, $"无效的噩梦回廊 Buff 卡编号: {request.BuffCardIndex}");
                state = AdvanceMissions(state, catalog, m =>
                    m.MissionType.Equals("Acquire Card Buff", StringComparison.OrdinalIgnoreCase), 1);
                break;

            case Client110NightmareOperation.FinishResult:
            {
                int maxFloor = catalog.EffectiveMaxClearFloor;
                int clearFloor = Math.Clamp(request.ClearFloor, (ushort)0, (ushort)maxFloor);
                int timeout = Math.Max(60, catalog.DungeonTimeoutSeconds);
                int elapsed = Math.Clamp(request.ElapsedSeconds, 1, timeout);
                ushort counterPermille = (ushort)Math.Min(1000, (int)request.CounterRatePermille);
                int breakCount = Math.Max(0, request.CounterSuccessCount);

                int remainingSec = Math.Max(0, timeout - elapsed);
                int score = clearFloor <= 0
                    ? 0
                    : clearFloor * catalog.ClearStageBonusPoint
                        + (counterPermille / 10) * catalog.CounterRateBonusPoint
                        + (clearFloor >= maxFloor ? remainingSec * catalog.TimeBonusPoint : 0);

                short rank = 1;
                int rawGrowthGain = 0;
                if (clearFloor > 0)
                {
                    if (!catalog.RankRewards.IsDefaultOrEmpty)
                    {
                        foreach (var tier in catalog.RankRewards)
                        {
                            if (score >= tier.MinScore && tier.Rank >= rank)
                            {
                                rank = tier.Rank;
                                rawGrowthGain = tier.RewardGrowthPoint;
                            }
                        }
                    }
                    else
                    {
                        rank = (short)Math.Clamp(1 + clearFloor / 2, 1, 9);
                        rawGrowthGain = clearFloor >= 2 ? 15 + rank * 2 : 0;
                    }
                }

                int weeklyRoom = Math.Max(0, catalog.WeeklyGrowthPointLimit - state.WeeklyGrowthEarned);
                int gainedGrowth = Math.Min(rawGrowthGain, weeklyRoom);
                bool isNewRecord = clearFloor > 0
                    && (clearFloor > state.BestFloor
                        || (clearFloor == state.BestFloor && score > state.BestScore));

                uint nextMask = UnlockNextCard(state.BookCardBitmask, catalog.MaxCardCount, clearFloor, maxFloor, rank, nowSec);
                int collectedCards = PopCount(nextMask);

                state = state with
                {
                    WeeklyGrowthEarned = state.WeeklyGrowthEarned + gainedGrowth,
                    TotalGrowthPoints = state.TotalGrowthPoints + gainedGrowth,
                    BestRank = isNewRecord ? rank : (clearFloor > 0 ? Math.Max(state.BestRank, rank) : state.BestRank),
                    BestFloor = isNewRecord ? clearFloor : state.BestFloor,
                    BestElapsedSeconds = isNewRecord ? elapsed : state.BestElapsedSeconds,
                    BestCounterRatePermille = isNewRecord ? counterPermille : state.BestCounterRatePermille,
                    BestScore = isNewRecord ? score : state.BestScore,
                    BookCardBitmask = nextMask
                };

                // 联动推进收录噩梦之书任务
                if (clearFloor >= 5)
                {
                    state = AdvanceMissions(state, catalog, m =>
                        m.MissionType.Equals("Dungeon Clear", StringComparison.OrdinalIgnoreCase)
                        && clearFloor >= Math.Max(1, m.Condition1), 1);
                }
                if (gainedGrowth > 0)
                {
                    state = AdvanceMissions(state, catalog, m =>
                        m.MissionType.Equals("Acquire Growth Point", StringComparison.OrdinalIgnoreCase), gainedGrowth);
                }
                if (clearFloor > 0)
                {
                    state = AdvanceMissions(state, catalog, m =>
                        m.MissionType.Equals("Dungeon Clear By Rank", StringComparison.OrdinalIgnoreCase)
                        && rank >= m.Condition0, 1);
                }
                state = SetMissionsAbsolute(state, catalog, m =>
                    m.MissionType.Equals("Collect Collection", StringComparison.OrdinalIgnoreCase), collectedCards);

                summary = new Client110NightmareResultSummary(
                    rank, clearFloor, elapsed, counterPermille, breakCount, score, gainedGrowth, isNewRecord);
                break;
            }

            case Client110NightmareOperation.UpdateGrowthPoints:
            {
                if (request.GrowthAction == 2) // 重置
                {
                    state = state with { GrowthSlotPoints = [0, 0, 0, 0, 0, 0, 0] };
                }
                else if (request.GrowthAction == 1) // 保存加点
                {
                    if (request.GrowthSlots is null || request.GrowthSlots.Length < Client110NightmareCloisterState.GrowthSlotCount)
                        return (null, "成长点槽位参数不足");
                    int maxSlotPoints = catalog.MaxGrowthSlotPoints;
                    int[] nextSlots = new int[Client110NightmareCloisterState.GrowthSlotCount];
                    long sum = 0;
                    for (int i = 0; i < Client110NightmareCloisterState.GrowthSlotCount; i++)
                    {
                        int v = request.GrowthSlots[i];
                        if (v < 0) return (null, "成长点不能为负值");
                        if (v > maxSlotPoints) return (null, $"单槽成长点超出上限（{v} > {maxSlotPoints}）");
                        nextSlots[i] = v;
                        sum += v;
                    }
                    if (sum > state.TotalGrowthPoints)
                        return (null, $"成长点不足（请求 {sum} > 可用 {state.TotalGrowthPoints}）");
                    state = state with { GrowthSlotPoints = [.. nextSlots] };
                }
                else
                {
                    return (null, $"不支持的成长点操作类型: {request.GrowthAction}");
                }
                break;
            }

            case Client110NightmareOperation.ClaimBookMission:
            {
                var cfg = catalog.FindMission(request.MissionId);
                if (cfg is null)
                    return (null, $"未知的收录噩梦之书任务: {request.MissionId}");

                var rec = state.GetMission(cfg.Id);
                if (!rec.IsCompleted || rec.IsRewarded)
                    return (null, $"任务 {cfg.Id} 尚未完成或已领取");

                if (cfg.Reward.TemplateId > 0 && cfg.Reward.Count > 0)
                {
                    pendingRewards.Add((
                        cfg.Reward,
                        "收录噩梦之书任务奖励",
                        $"完成收录噩梦之书任务（#{cfg.Id}），请查收奖励。",
                        $"nmc-mission-{cfg.Id}-{state.OperationSequence + 1}"));
                }

                var updatedRec = cfg.IsRepeat
                    ? new Client110NightmareMissionProgressRecord(cfg.Id, 0, false, false)
                    : rec with { IsRewarded = true };

                var missionsBuilder = state.BookMissions!.ToBuilder();
                missionsBuilder[cfg.Id.ToString(CultureInfo.InvariantCulture)] = updatedRec;
                state = state with { BookMissions = missionsBuilder.ToImmutable() };

                // 领取周任务后自动推进“完成每周任务”汇总任务 (id=4)
                if (cfg.ResetType.Equals("Weekly", StringComparison.OrdinalIgnoreCase)
                    && !cfg.MissionType.Equals("Complete Weekly Mission", StringComparison.OrdinalIgnoreCase))
                {
                    state = AdvanceMissions(state, catalog, m =>
                        m.MissionType.Equals("Complete Weekly Mission", StringComparison.OrdinalIgnoreCase), 1);
                }

                // 累加活动经验并自动结算跨过的 500/1000/1500 阶段奖励
                if (cfg.ExpReward > 0)
                {
                    state = ApplyBookExpAndMilestones(state, catalog, cfg.ExpReward, pendingRewards);
                }
                ackValue0 = cfg.Id;
                break;
            }

            default:
                return (null, $"不支持的噩梦回廊操作: {request.Operation}");
        }

        state = state with { OperationSequence = previous.OperationSequence + 1 };

        if (pendingRewards.Count > 0)
        {
            var activeChar = nextCharacter ?? throw new InvalidDataException("Selected character is absent");
            var beforeAssets = before ?? throw new InvalidDataException("Character assets are absent");
            var activeAssets = nextAssets ?? beforeAssets;
            var grants = new List<LocalAssetGrant>(pendingRewards.Count);
            foreach (var r in pendingRewards)
            {
                var template = catalog.GetRewardTemplate(r.Grant.TemplateId)
                    ?? fallbackTemplates?.Get(r.Grant.TemplateId)
                    ?? throw new InvalidDataException($"噩梦回廊奖励道具模板 {r.Grant.TemplateId} 不可用");
                grants.Add(LocalGiftBoxRules.Grant(template, r.Grant.Count, now));
            }

            try
            {
                nextAssets = LocalAssetMutations.PlanGrant(account, activeAssets, grants.ToArray());
                (nextAssets, _) = LocalContractActivation.ActivateNewInventoryContracts(beforeAssets, nextAssets, now);
                assetsChanged = true;
            }
            catch (InvalidDataException)
            {
                var workingCharacter = activeChar;
                for (int i = 0; i < pendingRewards.Count; i++)
                {
                    var r = pendingRewards[i];
                    var draft = new LocalSystemMailDraft(MailSender, r.MailTitle, r.MailBody, 0, [grants[i]]);
                    var delivery = LocalMailboxRules.Deliver(
                        workingCharacter.Id,
                        workingCharacter.Gameplay.Mailbox,
                        r.KeySuffix,
                        draft,
                        checked((uint)nowSec));
                    workingCharacter = workingCharacter with
                    {
                        Gameplay = workingCharacter.Gameplay with { Mailbox = delivery.Next }
                    };
                    if (delivery.Created)
                        mailDelivered = true;
                }
                nextCharacter = workingCharacter;
            }
        }

        return (new Client110NightmareCloisterPlan(
            request,
            previous,
            state,
            nextCharacter,
            nextAssets,
            nowSec,
            assetsChanged,
            mailDelivered,
            summary,
            ackValue0), "");
    }

    private static Client110NightmareCloisterState ApplyBookExpAndMilestones(
        Client110NightmareCloisterState state,
        Client110NightmareCloisterCatalogData catalog,
        int expDelta,
        List<(Client110NightmareRewardGrant Grant, string MailTitle, string MailBody, string KeySuffix)> pendingRewards)
    {
        ushort step = state.BookStep == 0 ? (ushort)1 : state.BookStep;
        ushort maxStep = catalog.MaxStepLevel == 0 ? (ushort)10 : catalog.MaxStepLevel;
        int exp = state.BookExp + expDelta;
        var claimed = state.ClaimedExpRewardKeys.IsDefault
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(state.ClaimedExpRewardKeys, StringComparer.Ordinal);

        while (step <= maxStep)
        {
            int req = catalog.GetStepRequiredExp(step);
            if (!catalog.BookExpRewards.IsDefaultOrEmpty)
            {
                foreach (var rw in catalog.BookExpRewards)
                {
                    if (rw.Step != step || exp < rw.GoalExp) continue;
                    string key = $"{rw.Step}:{rw.GoalExp}";
                    if (!claimed.Add(key)) continue;
                    if (rw.Reward.TemplateId > 0 && rw.Reward.Count > 0)
                    {
                        pendingRewards.Add((
                            rw.Reward,
                            $"收录噩梦之书 第{rw.Step}阶段奖励",
                            $"收录噩梦之书经验达到 {rw.GoalExp}，请查收阶段里程碑奖励。",
                            $"nmc-step-{rw.Step}-{rw.GoalExp}"));
                    }
                }
            }

            if (exp >= req && step < maxStep)
            {
                exp -= req;
                step++;
            }
            else
            {
                if (step >= maxStep && exp > req) exp = req;
                break;
            }
        }

        return state with
        {
            BookStep = step,
            BookExp = exp,
            ClaimedExpRewardKeys = [.. claimed.Order(StringComparer.Ordinal)]
        };
    }

    private static Client110NightmareCloisterState AdvanceMissions(
        Client110NightmareCloisterState state,
        Client110NightmareCloisterCatalogData catalog,
        Func<Client110NightmareBookMissionConfig, bool> predicate,
        int delta)
    {
        if (delta <= 0 || catalog.BookMissions.IsDefaultOrEmpty) return state;
        var builder = state.BookMissions!.ToBuilder();
        bool changed = false;
        foreach (var cfg in catalog.BookMissions)
        {
            if (!predicate(cfg)) continue;
            var rec = state.GetMission(cfg.Id);
            if (rec.IsRewarded && !cfg.IsRepeat) continue;
            if (rec.IsCompleted && cfg.IsRepeat) continue; // 等待玩家领取后重置
            int nextProg = Math.Min(cfg.Goal, rec.Progress + delta);
            bool completed = nextProg >= cfg.Goal;
            if (nextProg != rec.Progress || completed != rec.IsCompleted)
            {
                builder[cfg.Id.ToString(CultureInfo.InvariantCulture)] = rec with
                {
                    Progress = nextProg,
                    IsCompleted = completed
                };
                changed = true;
            }
        }
        return changed ? state with { BookMissions = builder.ToImmutable() } : state;
    }

    private static Client110NightmareCloisterState SetMissionsAbsolute(
        Client110NightmareCloisterState state,
        Client110NightmareCloisterCatalogData catalog,
        Func<Client110NightmareBookMissionConfig, bool> predicate,
        int value)
    {
        if (catalog.BookMissions.IsDefaultOrEmpty) return state;
        var builder = state.BookMissions!.ToBuilder();
        bool changed = false;
        foreach (var cfg in catalog.BookMissions)
        {
            if (!predicate(cfg)) continue;
            var rec = state.GetMission(cfg.Id);
            if (rec.IsRewarded) continue;
            int nextProg = Math.Clamp(value, rec.Progress, cfg.Goal);
            bool completed = nextProg >= cfg.Goal;
            if (nextProg != rec.Progress || completed != rec.IsCompleted)
            {
                builder[cfg.Id.ToString(CultureInfo.InvariantCulture)] = rec with
                {
                    Progress = nextProg,
                    IsCompleted = completed
                };
                changed = true;
            }
        }
        return changed ? state with { BookMissions = builder.ToImmutable() } : state;
    }

    private static uint UnlockNextCard(uint mask, int maxCards, int clearFloor, int maxFloor, short rank, long seed)
    {
        int limit = Math.Clamp(maxCards, 1, 32);
        if (clearFloor <= 0) return mask;
        // 每次通关解锁 1 张（全通 15 层或高评级额外解锁 1 张）
        int unlockCount = clearFloor >= maxFloor || rank >= 7 ? 2 : 1;
        uint cur = mask;
        for (int n = 0; n < unlockCount; n++)
        {
            var missing = new List<int>(limit);
            for (int bit = 0; bit < limit; bit++)
            {
                if ((cur & (1u << bit)) == 0) missing.Add(bit);
            }
            if (missing.Count == 0) break;
            int pick = missing[(int)(Math.Abs(seed + n * 17 + clearFloor * 31) % missing.Count)];
            cur |= 1u << pick;
        }
        return cur;
    }

    private static int PopCount(uint v) => System.Numerics.BitOperations.PopCount(v);
}

public sealed class Client110NightmareCloisterExecutor(
    ILocalAssetsStore assetsStore,
    IClient110NightmareCloisterStore nightmareStore,
    Client110NightmareCloisterCatalogData catalog,
    ILocalItemTemplates? fallbackTemplates,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110NightmareCloisterCommand req)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        var now = (clock ?? (() => DateTimeOffset.UtcNow))();

        CommandEffect Reject(string reason, Client110NightmareCloisterState? current = null) => new(
            "Client110NightmareCloister",
            new Client110NightmareCloisterOutcome(
                false,
                Client110NightmareCloisterRules.ApplyPeriodicResets(current ?? Client110NightmareCloisterState.Empty, catalog, now),
                Reason: reason,
                Account: account,
                Before: before,
                Assets: before));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject("LeaseLost");
        if (account.Selected is null)
            return Reject("Selected character is absent");

        Client110NightmareCloisterState? currentState = null;
        try
        {
            var candidate = before?.BelongsTo(account) == true ? before : null;
            before = await assetsStore.ReadAssetsAsync(account, candidate, token);
            LocalAssetsRules.Validate(before, account);
            currentState = await nightmareStore.ReadClient110NightmareCloisterAsync(account, token);

            var (plan, error) = Client110NightmareCloisterRules.Plan(
                req, account, before, currentState ?? Client110NightmareCloisterState.Empty, catalog, fallbackTemplates, now);
            if (plan is null)
                return Reject(error, currentState);

            if (Client110NightmareCloisterRules.SameState(plan.Previous, plan.Next)
                && !plan.AssetsChanged && !plan.MailDelivered && plan.ResultSummary is null)
            {
                return new CommandEffect(
                    "Client110NightmareCloister",
                    new Client110NightmareCloisterOutcome(
                        true, plan.Next, Account: account, Before: before, Assets: before, AckValue0: plan.AckValue0));
            }

            var write = await nightmareStore.PrepareClient110NightmareCloisterAsync(account, before, plan, token);
            try
            {
                var outcome = new Client110NightmareCloisterOutcome(
                    true,
                    plan.Next,
                    Account: write.ProposedAccount,
                    Before: before,
                    Assets: write.ProposedAssets,
                    AssetsChanged: plan.AssetsChanged,
                    MailDelivered: plan.MailDelivered,
                    ResultSummary: plan.ResultSummary,
                    AckValue0: plan.AckValue0);
                return new CommandEffect(
                    "Client110NightmareCloister",
                    Prepared: new LocalDungeonPreparedEffect(
                        write,
                        new CommandEffect("Client110NightmareCloister", outcome),
                        Reject("PersistenceFailure", currentState)));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Reject("LeaseLost", currentState); }
        catch (LocalEntryPersistenceException ex)
        {
            string detail = ex.InnerException is { } innerEx
                ? $"{ex.Phase}:{innerEx.GetType().Name}({ex.Data["MySqlErrorNumber"]}):{innerEx.Message}"
                : ex.Phase;
            return Reject(detail, currentState);
        }
        catch (InvalidDataException ex) { return Reject(ex.Message, currentState); }
    }
}
