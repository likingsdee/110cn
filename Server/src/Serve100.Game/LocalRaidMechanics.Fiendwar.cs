using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public enum FiendwarAreaKind : byte
{
    Normal = 0,
    Ally = 1,
    Radar = 2,
    Battery = 3,
    TopOutpost = 4,
    MidOutpost = 5,
    BotOutpost = 6,
    TopCommand = 7,
    MidCommand = 8,
    BotCommand = 9,
    TopBoss = 10,
    BotBoss = 11
}

public sealed record FiendwarEntity(uint Id, sbyte Kind, uint Difficulty);

public sealed record FiendwarEngagement(int AreaIndex, Guid PartyId, Guid RunId, byte TargetType, bool IsFacility, ulong BattleSeq, long EnteredAtTick);

public sealed record FiendwarDomainSnapshot(
    long Version,
    StageExecutionScope Scope,
    uint RngSeed,
    int RngCounter,
    ImmutableDictionary<int, FiendwarEntity> Enemies,
    ImmutableDictionary<int, FiendwarEntity> Monsters,
    ImmutableDictionary<int, FiendwarEngagement> Engaged,
    ImmutableHashSet<int> CapturedFacilities,
    int MerchantArea,
    ImmutableHashSet<int> WarningAreas,
    ImmutableDictionary<ushort, int> MemberAreas,
    ImmutableDictionary<ushort, int> MemberDeaths,
    ImmutableDictionary<ushort, long> MemberJailedUntilTick,
    long? BatteryPausedAtTick,
    bool BossRoundActive,
    long? BossGroggyUntilTick,
    bool TopBossRecovered,
    bool BotBossRecovered,
    byte SingleGuideRoute,
    uint NextEntityId,
    ulong NextBattleSeq)
{
    public ImmutableHashSet<Guid> PendingOverrunRunIds { get; init; } = ImmutableHashSet<Guid>.Empty;
}

public sealed record LocalRaidFiendwarActionRequest(
    StageExecutionScope Scope,
    long StageVersion,
    Guid EvidenceId,
    string BindingIdentity,
    int PrefixOrdinal,
    StageAction SourceAction,
    FiendwarDomainSnapshot Before,
    FiendwarDomainSnapshot After,
    ImmutableArray<int> ChangedAreas,
    ImmutableArray<StageTimerKey> DroppedTimers,
    bool FailFiendwar)
    : StageRuntimeDomainRequest, IStageFiendwarDomainEffect
{
    internal LocalRaidMechanicsPlanner? Issuer { get; init; }
}

public static class FiendwarDomainPlanner
{
    public const byte TargetEnemy = 1, TargetMonster = 2, TargetFacility = 0;
    public const sbyte KindRadar = 5, KindBattery = 6, KindOutpostBase = 7, KindCommandBase = 10, KindBoss = 13;
    public const uint MinDifficulty = 2, MaxDifficulty = 4;

    private static readonly StageSymbol AliveMonstersSymbol = new(97, "ALIVE MONSTER COUNT");
    private static readonly StageSymbol BossPatternStateSymbol = new(94, "BOSS PATTERN STATE");
    private static readonly StageSymbol TopBossStateSymbol = new(92, "TOP BOSS STATE");
    private static readonly StageSymbol BotBossStateSymbol = new(93, "BOT BOSS STATE");

    public static FiendwarDomainSnapshot Create(StageExecutionScope scope, StageProgram program, ImmutableArray<ushort> members, ulong seed)
    {
        int baseArea = BaseArea(program);
        var areas = ImmutableDictionary.CreateBuilder<ushort, int>();
        foreach (var uid in members)
            areas[uid] = baseArea;
        uint rngSeed = unchecked((uint)(seed ^ (seed >> 32)));
        if (rngSeed == 0) rngSeed = 1;
        byte guideRoute = (byte)(seed & 1);
        return new FiendwarDomainSnapshot(
            0, scope, rngSeed, 0,
            ImmutableDictionary<int, FiendwarEntity>.Empty,
            ImmutableDictionary<int, FiendwarEntity>.Empty,
            ImmutableDictionary<int, FiendwarEngagement>.Empty,
            ImmutableHashSet<int>.Empty,
            0,
            ImmutableHashSet<int>.Empty,
            areas.ToImmutable(),
            ImmutableDictionary<ushort, int>.Empty,
            ImmutableDictionary<ushort, long>.Empty,
            null, false, null, false, false,
            guideRoute, 1, 1);
    }

    public static int BaseArea(StageProgram program)
    {
        if (program.Stages.IsDefaultOrEmpty)
            return program.Mode == LocalRaidMode.Guide ? 33 : 2;
        var areas = program.Stages[0].Areas;
        if (!areas.IsDefaultOrEmpty)
            return areas[0].Index;
        return program.Mode == LocalRaidMode.Guide ? 33 : 2;
    }

    public static FiendwarAreaKind ParseAreaKind(StageAreaDefinition area)
    {
        foreach (string flag in area.Flags)
        {
            switch (flag)
            {
                case "ALLY AREA": return FiendwarAreaKind.Ally;
                case "RADAR AREA": return FiendwarAreaKind.Radar;
                case "BATTERY AREA": return FiendwarAreaKind.Battery;
                case "TOP OUTPOST AREA": return FiendwarAreaKind.TopOutpost;
                case "MID OUTPOST AREA": return FiendwarAreaKind.MidOutpost;
                case "BOT OUTPOST AREA": return FiendwarAreaKind.BotOutpost;
                case "TOP COMMAND CENTER AREA": return FiendwarAreaKind.TopCommand;
                case "MID COMMAND CENTER AREA": return FiendwarAreaKind.MidCommand;
                case "BOT COMMAND CENTER AREA": return FiendwarAreaKind.BotCommand;
                case "TOP BOSS AREA": return FiendwarAreaKind.TopBoss;
                case "BOT BOSS AREA": return FiendwarAreaKind.BotBoss;
            }
        }
        return FiendwarAreaKind.Normal;
    }

    public static StageAreaDefinition? FindArea(StageProgram program, int areaIndex)
    {
        if (program.Stages.IsDefaultOrEmpty) return null;
        return program.Stages[0].Areas.FirstOrDefault(a => a.Index == areaIndex);
    }

    public static StageAreaDefinition? FindAreaByDungeon(StageProgram program, uint dungeonId)
    {
        if (program.Stages.IsDefaultOrEmpty || dungeonId == 0) return null;
        return program.Stages[0].Areas.FirstOrDefault(a => (uint)a.DungeonId == dungeonId);
    }

    public static bool IsBossArea(StageAreaDefinition area)
        => ParseAreaKind(area) is FiendwarAreaKind.TopBoss or FiendwarAreaKind.BotBoss;

    public static bool IsBossDungeon(StageProgram program, uint dungeonId)
    {
        if (program.RaidType != 2 || program.Stages.IsDefaultOrEmpty) return false;
        if (program.Mode == LocalRaidMode.Guide)
            return program.Stages[0].Dungeons.Any(d => (uint)d.Id.Value == dungeonId);
        return FindAreaByDungeon(program, dungeonId) is { } a && IsBossArea(a);
    }

    public static string AreaStateRaw(StageProgram program, FiendwarDomainSnapshot snap, int area)
    {
        int baseArea = BaseArea(program);
        bool hasUser = area != baseArea && (snap.MemberAreas.Values.Contains(area) || snap.Engaged.ContainsKey(area));
        bool hasEnemy = snap.Enemies.ContainsKey(area);
        bool hasMonster = snap.Monsters.ContainsKey(area);
        if (hasUser && hasEnemy) return "user_enemy";
        if (hasUser && hasMonster) return "user_monster";
        if (hasEnemy && hasMonster) return "enemy_monster";
        if (hasEnemy) return "enemy";
        if (hasMonster) return "monster";
        return "empty";
    }

    public static bool IsPausableTimer(StageTimerKey key)
        => key.Family == StageTimerFamily.Named && key.Name is "move_enemy" or "warning_enemy"
            or "top_create_enemy" or "mid_create_enemy" or "bot_create_enemy";

    public static bool ShouldDeferTimer(FiendwarDomainSnapshot snap, StageTimerKey key)
        => snap.BatteryPausedAtTick is not null && key.RawA >= 2 && IsPausableTimer(key);

    public static bool HasFacilityStanding(StageExecutionState stage, FiendwarDomainSnapshot snap, StageAreaDefinition area, out sbyte kind)
    {
        kind = 0;
        switch (ParseAreaKind(area))
        {
            case FiendwarAreaKind.Radar:
                kind = KindRadar;
                return !snap.CapturedFacilities.Contains(area.Index);
            case FiendwarAreaKind.Battery:
                kind = KindBattery;
                return !snap.CapturedFacilities.Contains(area.Index);
            case FiendwarAreaKind.TopOutpost:
                kind = KindOutpostBase;
                return stage.Symbols.GetValueOrDefault(83) != 0;
            case FiendwarAreaKind.MidOutpost:
                kind = (sbyte)(KindOutpostBase + 1);
                return stage.Symbols.GetValueOrDefault(84) != 0;
            case FiendwarAreaKind.BotOutpost:
                kind = (sbyte)(KindOutpostBase + 2);
                return stage.Symbols.GetValueOrDefault(85) != 0;
            case FiendwarAreaKind.TopCommand:
                kind = KindCommandBase;
                return stage.Symbols.GetValueOrDefault(86) != 0;
            case FiendwarAreaKind.MidCommand:
                kind = (sbyte)(KindCommandBase + 1);
                return stage.Symbols.GetValueOrDefault(87) != 0;
            case FiendwarAreaKind.BotCommand:
                kind = (sbyte)(KindCommandBase + 2);
                return stage.Symbols.GetValueOrDefault(88) != 0;
            case FiendwarAreaKind.TopBoss:
            case FiendwarAreaKind.BotBoss:
                kind = KindBoss;
                return true;
            default:
                return false;
        }
    }

    public static bool CanEnterAreaDungeon(StageProgram program, StageExecutionState stage, FiendwarDomainSnapshot snap,
        StageAreaDefinition area, out byte targetType, out bool isFacility)
    {
        targetType = 0;
        isFacility = false;
        if (area.DungeonId <= 0 || snap.Engaged.ContainsKey(area.Index))
            return false;

        if (IsBossArea(area))
        {
            targetType = TargetFacility;
            isFacility = true;
            bool commandStanding = stage.Symbols.GetValueOrDefault(86) != 0
                || stage.Symbols.GetValueOrDefault(87) != 0
                || stage.Symbols.GetValueOrDefault(88) != 0;
            bool dgnOpen = stage.Dungeons.GetValueOrDefault(new(area.DungeonId), StageDungeonState.Hidden) == StageDungeonState.Open;
            return dgnOpen && (program.Mode == LocalRaidMode.Guide || !commandStanding);
        }

        if (program.Mode == LocalRaidMode.Guide
            && stage.Dungeons.TryGetValue(new(area.DungeonId), out var declaredState)
            && declaredState != StageDungeonState.Open)
            return false;

        if (snap.Enemies.ContainsKey(area.Index))
        {
            targetType = TargetEnemy;
            return true;
        }
        if (snap.Monsters.ContainsKey(area.Index))
        {
            targetType = TargetMonster;
            return true;
        }
        if (HasFacilityStanding(stage, snap, area, out _))
        {
            targetType = TargetFacility;
            isFacility = true;
            return true;
        }
        return false;
    }

    public static FiendwarDomainSnapshot WorkingSnapshot(StageProgram program, StageDomainPlanningContext context, FiendwarDomainSnapshot baseline)
    {
        var last = context.PlannedDomainRequests.OfType<LocalRaidFiendwarActionRequest>().LastOrDefault();
        return last?.After ?? baseline;
    }

    public static ImmutableArray<StageRuntimeDomainRequest> Plan(
        StageProgram program,
        StageDomainPlanningContext context,
        FiendwarDomainSnapshot current,
        StageAction action,
        Guid evidenceId,
        string bindingIdentity,
        int prefixOrdinal,
        LocalRaidMechanicsPlanner? issuer)
    {
        var requests = ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        var next = current;
        var changedAreas = new List<int>();
        var droppedTimers = new List<StageTimerKey>();
        bool fail = false;
        int baseArea = BaseArea(program);

        void RecordAreaChange(int area, string beforeState)
        {
            if (beforeState != AreaStateRaw(program, next, area))
                changedAreas.Add(area);
        }

        void DropMarch(int area)
        {
            droppedTimers.Add(new(StageTimerFamily.Named, area, 0, "move_enemy"));
            droppedTimers.Add(new(StageTimerFamily.Named, area, 0, "warning_enemy"));
        }

        void PlaceEnemy(int area, FiendwarEntity incoming)
        {
            string beforeState = AreaStateRaw(program, next, area);
            var enemies = next.Enemies;
            var overrun = next.PendingOverrunRunIds;
            bool grow = false;
            if (next.Engaged.TryGetValue(area, out var eng))
            {
                overrun = overrun.Add(eng.RunId);
                next = next with { Engaged = next.Engaged.Remove(area) };
                grow = true;
            }
            if (enemies.TryGetValue(area, out var existing))
            {
                incoming = existing;
                grow = true;
            }
            if (grow && incoming.Difficulty < MaxDifficulty)
                incoming = incoming with { Difficulty = incoming.Difficulty + 1 };
            next = next with
            {
                Enemies = enemies.SetItem(area, incoming),
                WarningAreas = next.WarningAreas.Remove(area),
                PendingOverrunRunIds = overrun
            };
            RecordAreaChange(area, beforeState);
        }

        int NextRand(int maxExclusive)
        {
            if (maxExclusive <= 1) return 0;
            uint h = next.RngSeed ^ (uint)(next.RngCounter + 1) * 0x9E3779B9U;
            h ^= h >> 16;
            h *= 0x85EBCA6BU;
            h ^= h >> 13;
            h *= 0xC2B2AE35U;
            h ^= h >> 16;
            next = next with { RngCounter = next.RngCounter + 1 };
            return (int)(h % (uint)maxExclusive);
        }

        void SyncAliveMonsters()
        {
            if (program.Symbols.TryGetValue(AliveMonstersSymbol.Name, out var sym))
            {
                int prevCount = context.Symbols.GetValueOrDefault(sym.Key);
                int curCount = next.Monsters.Count;
                if (prevCount != curCount)
                    requests.Add(new StageDomainSymbolValueRequest(sym, prevCount, curCount, bindingIdentity));
            }
        }

        switch (action)
        {
            case StageFiendwarCreateEnemy create:
            {
                if (FindArea(program, create.AreaIndex) is not null)
                {
                    var rates = program.Special.Fiendwar?.EnemyCreateRates is { IsDefaultOrEmpty: false } r
                        ? r : [(1, 30000), (2, 30000), (3, 30000), (4, 10000)];
                    int total = rates.Sum(x => Math.Max(0, x.Weight));
                    int roll = total > 0 ? NextRand(total) : 0;
                    sbyte kind = (sbyte)rates[0].Kind;
                    foreach (var row in rates)
                    {
                        if (roll < row.Weight) { kind = (sbyte)row.Kind; break; }
                        roll -= Math.Max(0, row.Weight);
                    }
                    uint entityId = next.NextEntityId;
                    next = next with { NextEntityId = entityId + 1 };
                    PlaceEnemy(create.AreaIndex, new(entityId, kind, MinDifficulty));
                }
                break;
            }
            case StageFiendwarMoveEnemy move:
            {
                if (next.Enemies.TryGetValue(move.FromArea, out var legion)
                    && !next.Engaged.ContainsKey(move.FromArea)
                    && FindArea(program, move.ToArea) is not null)
                {
                    string beforeFrom = AreaStateRaw(program, next, move.FromArea);
                    next = next with { Enemies = next.Enemies.Remove(move.FromArea) };
                    DropMarch(move.FromArea);
                    RecordAreaChange(move.FromArea, beforeFrom);
                    PlaceEnemy(move.ToArea, legion);
                }
                break;
            }
            case StageFiendwarWarningEnemy warn:
                next = next with { WarningAreas = next.WarningAreas.Add(warn.AreaIndex) };
                break;
            case StageFiendwarDeleteMonster del:
            {
                if (next.Monsters.ContainsKey(del.RawValue)
                    && !(next.Engaged.TryGetValue(del.RawValue, out var eng) && eng.TargetType == TargetMonster))
                {
                    string before = AreaStateRaw(program, next, del.RawValue);
                    next = next with { Monsters = next.Monsters.Remove(del.RawValue) };
                    RecordAreaChange(del.RawValue, before);
                    SyncAliveMonsters();
                }
                break;
            }
            case StageFiendwarDeleteAllEnemy:
            {
                var areas = next.Enemies.Keys.OrderBy(k => k).ToArray();
                foreach (int a in areas)
                {
                    string before = AreaStateRaw(program, next, a);
                    next = next with { Enemies = next.Enemies.Remove(a), WarningAreas = next.WarningAreas.Remove(a) };
                    DropMarch(a);
                    RecordAreaChange(a, before);
                }
                break;
            }
            case StageFiendwarCreateMonsters:
            {
                var stage = program.Stages[0];
                var free = stage.Areas.Where(a =>
                    ParseAreaKind(a) == FiendwarAreaKind.Normal && a.DungeonId > 0
                    && a.Index != baseArea
                    && !next.Enemies.ContainsKey(a.Index)
                    && !next.Monsters.ContainsKey(a.Index)
                    && !next.Engaged.ContainsKey(a.Index)
                    && next.MerchantArea != a.Index
                    && !next.MemberAreas.Values.Contains(a.Index)).Select(a => a.Index).ToList();
                while (next.Monsters.Count < 3 && free.Count > 0)
                {
                    int pickIdx = NextRand(free.Count);
                    int areaIdx = free[pickIdx];
                    free.RemoveAt(pickIdx);
                    sbyte kind = (sbyte)(1 + NextRand(2));
                    uint id = next.NextEntityId;
                    string before = AreaStateRaw(program, next, areaIdx);
                    next = next with { NextEntityId = id + 1, Monsters = next.Monsters.SetItem(areaIdx, new(id, kind, MinDifficulty)) };
                    RecordAreaChange(areaIdx, before);
                }
                SyncAliveMonsters();
                break;
            }
            case StageFiendwarCreateMerchant:
            {
                var candidates = program.Special.Fiendwar?.MerchantCreatePositions is { IsDefaultOrEmpty: false } mpos
                    ? mpos.Select(x => x.Area).Where(a => FindArea(program, a) is not null && AreaStateRaw(program, next, a) == "empty").Distinct().ToArray()
                    : Array.Empty<int>();
                if (candidates.Length > 0)
                    next = next with { MerchantArea = candidates[NextRand(candidates.Length)] };
                break;
            }
            case StageFiendwarSingleCreateEnemy se:
            {
                if (FindArea(program, se.AreaIndex) is { } areaDef)
                {
                    uint id = next.NextEntityId;
                    next = next with { NextEntityId = id + 1 };
                    PlaceEnemy(se.AreaIndex, new(id, (sbyte)se.EnemyTypeRaw, MinDifficulty));
                    if (se.EnemyTypeRaw == KindBoss && areaDef.DungeonId > 0
                        && context.Dungeons.TryGetValue(new(areaDef.DungeonId), out var st) && st == StageDungeonState.Hidden)
                    {
                        requests.Add(new StageDomainDungeonStateValueRequest(new(areaDef.DungeonId), StageDungeonState.Hidden, StageDungeonState.Open, bindingIdentity));
                    }
                }
                break;
            }
            case StageFiendwarSingleCreateMonster sm:
            {
                if (FindArea(program, sm.AreaIndex) is not null)
                {
                    uint id = next.NextEntityId;
                    string before = AreaStateRaw(program, next, sm.AreaIndex);
                    next = next with
                    {
                        NextEntityId = id + 1,
                        Monsters = next.Monsters.SetItem(sm.AreaIndex, new(id, (sbyte)sm.EnemyTypeRaw, MinDifficulty))
                    };
                    RecordAreaChange(sm.AreaIndex, before);
                    SyncAliveMonsters();
                }
                break;
            }
            case StageFiendwarBossPatternInit:
            {
                int mask = program.Symbols.TryGetValue(BossPatternStateSymbol.Name, out var patSym)
                    ? context.Symbols.GetValueOrDefault(patSym.Key) : 0;
                if (!next.BossRoundActive)
                {
                    next = next with { BossRoundActive = true, TopBossRecovered = false, BotBossRecovered = false };
                    mask = 1111;
                    if (program.Symbols.TryGetValue(BossPatternStateSymbol.Name, out var ps) && context.Symbols.GetValueOrDefault(ps.Key) != 1111)
                        requests.Add(new StageDomainSymbolValueRequest(ps, context.Symbols.GetValueOrDefault(ps.Key), 1111, bindingIdentity));
                }
                if (next.BossGroggyUntilTick is null)
                    AssignBossPlanets(program, context, ref next, mask, bindingIdentity, requests, NextRand);
                break;
            }
            case StageFiendwarFail:
                fail = true;
                break;
            default:
                throw new InvalidDataException("Unsupported Fiendwar domain action: " + action.GetType().Name);
        }

        next = next with { Version = checked(next.Version + 1) };
        requests.Insert(0, new LocalRaidFiendwarActionRequest(context.Scope, context.InputVersion, evidenceId, bindingIdentity, prefixOrdinal, action,
            current, next, changedAreas.ToImmutableArray(), droppedTimers.ToImmutableArray(), fail) { Issuer = issuer });
        return requests.ToImmutable();
    }

    private static void AssignBossPlanets(
        StageProgram program,
        StageDomainPlanningContext context,
        ref FiendwarDomainSnapshot next,
        int mask,
        string bindingIdentity,
        ImmutableArray<StageRuntimeDomainRequest>.Builder requests,
        Func<int, int> nextRand)
    {
        if (!program.Symbols.TryGetValue(TopBossStateSymbol.Name, out var topSym)
            || !program.Symbols.TryGetValue(BotBossStateSymbol.Name, out var botSym))
            return;

        int[] weights = [1000, 100, 10, 1];
        int topState = context.Symbols.GetValueOrDefault(topSym.Key);
        int botState = context.Symbols.GetValueOrDefault(botSym.Key);

        int Pick(int otherState)
        {
            var avail = new List<int>(4);
            for (int i = 0; i < 4; i++)
            {
                int planet = 5 + i;
                if ((mask / weights[i]) % 10 != 0 && otherState != planet)
                    avail.Add(planet);
            }
            return avail.Count > 0 ? avail[nextRand(avail.Count)] : 0;
        }

        if (topState == 4)
        {
            int p = Pick(botState);
            if (p > 0)
            {
                topState = p;
                requests.Add(new StageDomainSymbolValueRequest(topSym, 4, p, bindingIdentity));
            }
        }
        if (botState == 4)
        {
            int p = Pick(topState);
            if (p > 0)
            {
                botState = p;
                requests.Add(new StageDomainSymbolValueRequest(botSym, 4, p, bindingIdentity));
            }
        }
    }

    public static StageAreaDefinition? ResolveRunArea(StageProgram program, FiendwarDomainSnapshot snap, LocalRaidSharedRun run)
    {
        if (snap.Engaged.Values.FirstOrDefault(e => e.RunId == run.RunId) is { } engaged)
            return FindArea(program, engaged.AreaIndex);
        if (snap.MemberAreas.TryGetValue(run.Leader.Uid, out int memberArea)
            && FindArea(program, memberArea) is { } leaderArea
            && (uint)leaderArea.DungeonId == run.Prepared.Dungeon)
            return leaderArea;
        return FindAreaByDungeon(program, run.Prepared.Dungeon);
    }

    public static bool CanMoveToArea(
        StageProgram program, FiendwarDomainSnapshot snap, ushort uid, int toArea, long nowTick, long frequency,
        out int fromArea, out int jailedSeconds)
    {
        jailedSeconds = 0;
        int baseArea = BaseArea(program);
        fromArea = snap.MemberAreas.GetValueOrDefault(uid, baseArea);
        if (snap.MemberJailedUntilTick.TryGetValue(uid, out long jailUntil) && jailUntil > nowTick && toArea != baseArea)
        {
            jailedSeconds = Math.Max(1, (int)Math.Ceiling((double)(jailUntil - nowTick) / Math.Max(1L, frequency)));
            return false;
        }
        if (fromArea == toArea)
            return true;
        var fromDef = FindArea(program, fromArea);
        var toDef = FindArea(program, toArea);
        if (fromDef is null || toDef is null)
            return false;
        return fromDef.MoveAvailableAreas.Contains(toArea);
    }

    public static FiendwarDomainSnapshot MoveMembersToArea(
        StageProgram program, FiendwarDomainSnapshot snap, IEnumerable<ushort> uids, int toArea, out ImmutableArray<int> changedAreas)
    {
        var areaBuilder = ImmutableArray.CreateBuilder<int>();
        var touched = new HashSet<int> { toArea };
        var areaMap = snap.MemberAreas;
        int baseArea = BaseArea(program);
        foreach (ushort uid in uids)
        {
            int from = areaMap.GetValueOrDefault(uid, baseArea);
            touched.Add(from);
            areaMap = areaMap.SetItem(uid, toArea);
        }
        var next = snap with { Version = checked(snap.Version + 1), MemberAreas = areaMap };
        foreach (int area in touched.OrderBy(x => x))
        {
            if (AreaStateRaw(program, snap, area) != AreaStateRaw(program, next, area))
                areaBuilder.Add(area);
        }
        changedAreas = areaBuilder.ToImmutable();
        return next;
    }

    public static FiendwarDomainSnapshot ApplyEngagement(
        FiendwarDomainSnapshot snap, int area, Guid partyId, Guid runId, byte targetType, bool isFacility, IEnumerable<ushort> members, long enteredAtTick)
    {
        ulong seq = snap.NextBattleSeq;
        var areaMap = snap.MemberAreas;
        foreach (ushort uid in members)
            areaMap = areaMap.SetItem(uid, area);
        return snap with
        {
            Version = checked(snap.Version + 1),
            NextBattleSeq = seq + 1,
            MemberAreas = areaMap,
            Engaged = snap.Engaged.SetItem(area, new(area, partyId, runId, targetType, isFacility, seq, enteredAtTick))
        };
    }

    public static FiendwarDomainSnapshot FinishBattle(
        StageProgram program,
        FiendwarDomainSnapshot snap,
        StageExecutionState stage,
        int area,
        Guid runId,
        bool cleared,
        IEnumerable<ushort> members,
        long tick,
        long frequency,
        out int imprisonedSeconds,
        out List<(int Key, int Value)> symbolUpdates)
    {
        imprisonedSeconds = 0;
        symbolUpdates = new List<(int, int)>();
        snap.Engaged.TryGetValue(area, out var eng);
        bool matchesEng = eng is not null && eng.RunId == runId;
        var next = snap with
        {
            Version = checked(snap.Version + 1),
            Engaged = matchesEng ? snap.Engaged.Remove(area) : snap.Engaged
        };

        var areaDef = FindArea(program, area);
        if (cleared)
        {
            if (matchesEng)
            {
                if (eng!.TargetType == TargetEnemy)
                {
                    next = next with { Enemies = next.Enemies.Remove(area), WarningAreas = next.WarningAreas.Remove(area) };
                }
                else if (eng.TargetType == TargetMonster)
                {
                    next = next with { Monsters = next.Monsters.Remove(area) };
                    if (program.Symbols.TryGetValue(AliveMonstersSymbol.Name, out var sym))
                        symbolUpdates.Add((sym.Key, next.Monsters.Count));
                }
                else if (eng.IsFacility && areaDef is not null)
                {
                    switch (ParseAreaKind(areaDef))
                    {
                        case FiendwarAreaKind.Radar:
                            next = next with { CapturedFacilities = next.CapturedFacilities.Add(area) };
                            symbolUpdates.Add((81, 1));
                            break;
                        case FiendwarAreaKind.Battery:
                            next = next with { CapturedFacilities = next.CapturedFacilities.Add(area) };
                            symbolUpdates.Add((82, 1));
                            break;
                        case FiendwarAreaKind.TopOutpost: symbolUpdates.Add((83, 0)); break;
                        case FiendwarAreaKind.MidOutpost: symbolUpdates.Add((84, 0)); break;
                        case FiendwarAreaKind.BotOutpost: symbolUpdates.Add((85, 0)); break;
                        case FiendwarAreaKind.TopCommand: symbolUpdates.Add((86, 0)); break;
                        case FiendwarAreaKind.MidCommand: symbolUpdates.Add((87, 0)); break;
                        case FiendwarAreaKind.BotCommand: symbolUpdates.Add((88, 0)); break;
                    }
                }
            }
            if (areaDef is not null && IsBossArea(areaDef))
            {
                int stateSym = ParseAreaKind(areaDef) == FiendwarAreaKind.TopBoss ? 92 : 93;
                if (stage.Symbols.GetValueOrDefault(stateSym) is >= 4 and <= 9)
                    symbolUpdates.Add((stateSym, 10));
            }
        }
        else
        {
            if (!matchesEng)
            {
                return next.PendingOverrunRunIds.Contains(runId)
                    ? next with { PendingOverrunRunIds = next.PendingOverrunRunIds.Remove(runId) }
                    : snap;
            }
            int baseArea = BaseArea(program);
            var imprisonVec = program.Special.Fiendwar?.DieImprisonTimeSeconds is { IsDefaultOrEmpty: false } v
                ? v : [20, 30, 50, 80, 120];
            var deaths = next.MemberDeaths;
            var jailed = next.MemberJailedUntilTick;
            var locs = next.MemberAreas;
            foreach (ushort uid in members)
            {
                int d = deaths.GetValueOrDefault(uid) + 1;
                deaths = deaths.SetItem(uid, d);
                int sec = imprisonVec[Math.Min(d, imprisonVec.Length) - 1];
                imprisonedSeconds = Math.Max(imprisonedSeconds, sec);
                jailed = jailed.SetItem(uid, checked(tick + sec * frequency));
                locs = locs.SetItem(uid, baseArea);
            }
            next = next with
            {
                MemberDeaths = deaths,
                MemberJailedUntilTick = jailed,
                MemberAreas = locs,
                PendingOverrunRunIds = next.PendingOverrunRunIds.Remove(runId)
            };
        }
        return next;
    }

    public static bool TryResolveSourceSymbol(
        StageProgram program,
        StageExecutionState stage,
        LocalRaidSharedRun run,
        uint key,
        uint value,
        byte mode,
        out int? newStageSymbolKey,
        out int newStageSymbolValue)
    {
        newStageSymbolKey = null;
        newStageSymbolValue = 0;
        if (stage.Scope.RaidType != 2)
            return false;

        bool inTopBoss = run.Prepared.Dungeon == 291100364;
        bool inBotBoss = run.Prepared.Dungeon == 291100339;
        bool inSingleFinal = program.Mode == LocalRaidMode.Guide && run.Prepared.Dungeon == 5356;

        // C654 in ordinary Fiendwar Cosmofiend Rosen rooms updates boss states / HP / pattern mask
        bool allowed = (inTopBoss && key is 92 or 94 or 95)
            || (inBotBoss && key is 93 or 94 or 96)
            || (inSingleFinal && key is 94 or 95 or 96)
            || (program.Mode == LocalRaidMode.Guide && key is 81 or 82);
        if (!allowed || key > int.MaxValue || value > int.MaxValue)
            return false;

        int intKey = (int)key;
        int current = stage.Symbols.GetValueOrDefault(intKey);
        int nextVal = mode switch
        {
            0 => (int)value,
            1 => checked(current + (int)value),
            2 => Math.Max(0, current - (int)value),
            _ => current
        };
        newStageSymbolKey = intKey;
        newStageSymbolValue = nextVal;
        return true;
    }
}
