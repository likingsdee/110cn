using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record AntonDomainSnapshot(
    StageExecutionScope Scope,
    long Version,
    ulong OwnerSeed,
    ImmutableArray<StageDungeonId> OpenedHatcheries,
    StageDungeonId? InfectedDungeon,
    bool BarrierBrokenSymbol111,
    long? NextShieldChargeAtTick);

public sealed record LocalRaidAntonHatcheryRequest(
    StageExecutionScope Scope,
    long StageVersion,
    Guid EvidenceId,
    string BindingIdentity,
    int PrefixOrdinal,
    StageAntonOpenRandomHatchery SourceAction,
    AntonDomainSnapshot After) : StageRuntimeDomainRequest
{
    internal LocalRaidMechanicsPlanner? Issuer { get; init; }
}

internal static class AntonDomainPlanner
{
    internal static readonly StageSymbol NativeBarrier111 = new(111, "BLACK VOLCANO NATIVE BARRIER");

    public static AntonDomainSnapshot Create(StageExecutionScope scope, ulong ownerSeed)
        => new(scope, 0, ownerSeed, ImmutableArray<StageDungeonId>.Empty, null, false, null);

    public static ImmutableArray<StageRuntimeDomainRequest> PlanOpenHatchery(
        StageProgram program,
        StageDomainPlanningContext context,
        AntonDomainSnapshot current,
        StageAntonOpenRandomHatchery action,
        Guid evidenceId,
        string bindingIdentity,
        int prefixOrdinal,
        LocalRaidMechanicsPlanner issuer)
    {
        var pool = program.Special.Anton is { HatcheryDungeons.IsDefaultOrEmpty: false } cfg
            ? cfg.HatcheryDungeons
            : [new(221), new(222), new(223), new(224)];
        int pick = program.Special.Anton is { HatcheryPickCount: > 0 } p ? Math.Min(p.HatcheryPickCount, pool.Length) : Math.Min(3, pool.Length);
        var list = pool.ToList();
        ulong rng = current.OwnerSeed ^ ((ulong)(uint)context.Scope.PhaseGeneration * 0x9E3779B97F4A7C15UL) ^ 0xA4701B5E2D3C4A19UL;
        ulong NextU64()
        {
            rng ^= rng >> 12;
            rng ^= rng << 25;
            rng ^= rng >> 27;
            return rng * 0x2545F4914F6CDD1DUL;
        }
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = (int)(NextU64() % (uint)(i + 1));
            (list[i], list[j]) = (list[j], list[i]);
        }
        var selected = list.Take(pick).OrderBy(d => d.Value).ToImmutableArray();
        var infected = selected.Length > 0 ? selected[(int)(NextU64() % (uint)selected.Length)] : (StageDungeonId?)null;

        var requests = ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        var after = current with
        {
            Version = checked(current.Version + 1),
            OpenedHatcheries = selected,
            InfectedDungeon = infected
        };
        requests.Add(new LocalRaidAntonHatcheryRequest(
            context.Scope, context.InputVersion, evidenceId, bindingIdentity, prefixOrdinal, action, after) { Issuer = issuer });

        foreach (var dgn in selected)
        {
            var beforeState = context.Dungeons.GetValueOrDefault(dgn, StageDungeonState.Hidden);
            if (beforeState != StageDungeonState.Open)
                requests.Add(new StageDomainDungeonStateValueRequest(dgn, beforeState, StageDungeonState.Open, bindingIdentity));
        }

        if (infected is { } inf)
        {
            if (program.Symbols.Values.FirstOrDefault(s => s.Key == 7) is { Key: 7 } existSym)
            {
                int prev7 = context.Symbols.GetValueOrDefault(7);
                if (prev7 != 1)
                    requests.Add(new StageDomainSymbolValueRequest(existSym, prev7, 1, bindingIdentity));
            }
            if (program.Symbols.Values.FirstOrDefault(s => s.Key == 8) is { Key: 8 } idxSym)
            {
                int prev8 = context.Symbols.GetValueOrDefault(8);
                if (prev8 != inf.Value)
                    requests.Add(new StageDomainSymbolValueRequest(idxSym, prev8, inf.Value, bindingIdentity));
            }
        }
        return requests.ToImmutable();
    }

    public static (AntonDomainSnapshot After, int? NewBarrierValue) AdvanceShield(
        StageProgram program,
        StageExecutionState stage,
        AntonDomainSnapshot current,
        long tick,
        long frequency)
    {
        if (stage.Scope is not { RaidType: 0, StageIndex: 1 } || stage.Cleared)
            return (current, null);

        var volcanoState = stage.Dungeons.GetValueOrDefault(new(219), StageDungeonState.Hidden);
        if (volcanoState != StageDungeonState.Open)
        {
            var stopped = current.NextShieldChargeAtTick is not null || current.BarrierBrokenSymbol111 || current.InfectedDungeon is not null
                ? current with { NextShieldChargeAtTick = null, BarrierBrokenSymbol111 = false, InfectedDungeon = null }
                : current;
            return (stopped, null);
        }

        int barrier = stage.Symbols.GetValueOrDefault(110);
        if (barrier >= 10000)
        {
            var full = current.NextShieldChargeAtTick is not null || current.BarrierBrokenSymbol111
                ? current with { NextShieldChargeAtTick = null, BarrierBrokenSymbol111 = false }
                : current;
            return (full, null);
        }

        if (current.NextShieldChargeAtTick is not { } due)
            return (current with { NextShieldChargeAtTick = checked(tick + frequency) }, null);

        if (tick < due)
            return (current, null);

        long seconds = Math.Max(1L, (tick - due) / frequency + 1L);
        int rate = program.Special.Anton?.ShieldChargeRateA is > 0 and int r ? r : 17;
        int nextBarrier = (int)Math.Min(10000L, Math.Max(0, barrier) + seconds * rate);
        bool broken = nextBarrier < 10000 && (current.BarrierBrokenSymbol111 || barrier <= 0);
        long? nextDue = nextBarrier >= 10000 ? null : checked(due + seconds * frequency);
        var updated = current with
        {
            Version = checked(current.Version + 1),
            BarrierBrokenSymbol111 = broken,
            NextShieldChargeAtTick = nextDue
        };
        return (updated, nextBarrier != barrier ? nextBarrier : null);
    }

    public static AntonDomainSnapshot OnBarrierChanged(AntonDomainSnapshot current, int afterBarrier, long tick, long frequency)
    {
        if (afterBarrier <= 0)
            return current with { BarrierBrokenSymbol111 = true, NextShieldChargeAtTick = current.NextShieldChargeAtTick ?? checked(tick + frequency) };
        if (afterBarrier >= 10000)
            return current with { BarrierBrokenSymbol111 = false, NextShieldChargeAtTick = null };
        return current with { NextShieldChargeAtTick = current.NextShieldChargeAtTick ?? checked(tick + frequency) };
    }

    public static bool TryResolveSourceSymbol(
        StageProgram program,
        StageExecutionState stage,
        LocalRaidSharedRun run,
        uint key,
        uint value,
        byte mode,
        out int? newStageSymbolKey,
        out int newStageSymbolValue,
        out (int Key, int Value)? nativeBonusSymbol)
    {
        newStageSymbolKey = null;
        newStageSymbolValue = 0;
        nativeBonusSymbol = null;
        if (stage.Scope.RaidType != 0)
            return false;

        if (stage.Scope.StageIndex == 1 && run.Prepared.Dungeon is 218 or 221 or 222 or 223 or 224)
        {
            if (key == 110)
            {
                int current = stage.Symbols.GetValueOrDefault(110);
                int target = mode switch
                {
                    0 => Math.Clamp(unchecked((int)value), 0, Math.Max(0, current)),
                    2 => Math.Max(0, current - (int)Math.Min(value, 10000U)),
                    _ => -1
                };
                if (target < 0) return false;
                newStageSymbolKey = 110;
                newStageSymbolValue = target;
                return true;
            }
            if (key is >= 20000 and <= 20003 && mode == 0 && value == 1
                && run.Prepared.Dungeon == 221 + (key - 20000))
            {
                nativeBonusSymbol = (checked((int)key), 1);
                return true;
            }
        }

        // Known decorative/room-local ACT symbols in Anton (e.g. 30 strongleg switch, 101..105 mission markers)
        if (key is 30 or >= 101 and <= 105 && mode is 0 or 1 or 2)
        {
            nativeBonusSymbol = (checked((int)key), checked((int)value));
            return true;
        }
        return false;
    }
}
