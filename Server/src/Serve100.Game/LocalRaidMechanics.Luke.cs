using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LukeDomainSnapshot(
    StageExecutionScope Scope,
    long Version,
    ulong OwnerSeed,
    ImmutableDictionary<Guid, int> RunSanctumContributions,
    ImmutableDictionary<Guid, int> PartyLockouts,
    bool LightBarrierBroken113,
    bool DarkBarrierBroken114,
    int CardPatternA,
    int CardPatternB,
    int CardPatternC);

public sealed record LocalRaidLukeActionRequest(
    StageExecutionScope Scope,
    long StageVersion,
    Guid EvidenceId,
    string BindingIdentity,
    int PrefixOrdinal,
    StageAction SourceAction,
    LukeDomainSnapshot After,
    bool FailPhase) : StageRuntimeDomainRequest
{
    internal LocalRaidMechanicsPlanner? Issuer { get; init; }
}

internal static class LukeDomainPlanner
{
    internal static readonly StageSymbol LightBarrier113 = new(113, "LUKE LIGHT BARRIER BREAK");
    internal static readonly StageSymbol DarkBarrier114 = new(114, "LUKE DARK BARRIER BREAK");

    public static LukeDomainSnapshot Create(StageProgram program, StageExecutionScope scope, ulong ownerSeed)
    {
        var slots = new[] { 0, 3, 6, 9, 12 };
        if (program.Special.Luke is { CardSetMapInfo.IsDefaultOrEmpty: false } cfg && cfg.CardSetMapInfo.Length >= 3)
        {
            int groups = cfg.CardSetMapInfo.Length / 3;
            slots = Enumerable.Range(0, groups).Select(g => cfg.CardSetMapInfo[g * 3]).ToArray();
        }
        int a = slots[(int)(ownerSeed % (uint)slots.Length)];
        int b = slots[(int)((ownerSeed >> 8) % (uint)slots.Length)];
        int c = slots[(int)((ownerSeed >> 16) % (uint)slots.Length)];
        return new(
            scope, 0, ownerSeed,
            ImmutableDictionary<Guid, int>.Empty,
            ImmutableDictionary<Guid, int>.Empty,
            false, false, a, b, c);
    }

    public static ImmutableArray<StageRuntimeDomainRequest> PlanAction(
        StageProgram program,
        StageDomainPlanningContext context,
        LukeDomainSnapshot current,
        StageAction action,
        LocalRaidSharedRun? targetRun,
        Guid evidenceId,
        string bindingIdentity,
        int prefixOrdinal,
        LocalRaidMechanicsPlanner issuer)
    {
        var list = ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        if (action is StageLukeResetSanctumObject reset)
        {
            int contrib = targetRun is not null && current.RunSanctumContributions.TryGetValue(targetRun.RunId, out int count) ? count : 0;
            var nextMap = targetRun is not null ? current.RunSanctumContributions.Remove(targetRun.RunId) : current.RunSanctumContributions;
            var after = current with { Version = checked(current.Version + 1), RunSanctumContributions = nextMap };
            list.Add(new LocalRaidLukeActionRequest(context.Scope, context.InputVersion, evidenceId, bindingIdentity, prefixOrdinal, action, after, false) { Issuer = issuer });

            var sym = SanctumObjectSymbol(program, reset.Dungeon);
            if (sym is not null && contrib > 0)
            {
                int before = context.Symbols.GetValueOrDefault(sym.Value.Key);
                int nextVal = Math.Max(0, before - contrib);
                if (nextVal != before)
                    list.Add(new StageDomainSymbolValueRequest(sym.Value, before, nextVal, bindingIdentity));
            }
            return list.ToImmutable();
        }

        bool fail = action is StageLukeFailPhase;
        var nextDomain = current with { Version = checked(current.Version + 1) };
        list.Add(new LocalRaidLukeActionRequest(context.Scope, context.InputVersion, evidenceId, bindingIdentity, prefixOrdinal, action, nextDomain, fail) { Issuer = issuer });
        return list.ToImmutable();
    }

    public static StageSymbol? SanctumObjectSymbol(StageProgram program, StageDungeonId dungeon)
    {
        var decl = program.Stages.SelectMany(s => s.Dungeons).FirstOrDefault(d => d.Id == dungeon);
        if (decl?.DestroyObjectSymbol is { } sym) return sym;
        int key = dungeon.Value switch { 5054 => 117, 5055 => 118, 5056 => 119, _ => 0 };
        return key == 0 ? null : program.Symbols.Values.FirstOrDefault(s => s.Key == key);
    }

    public static int ComputeEnergyControlTier(StageProgram program, ImmutableDictionary<int, int> symbols)
    {
        int total = symbols.GetValueOrDefault(117) + symbols.GetValueOrDefault(118) + symbols.GetValueOrDefault(119);
        var thresholds = program.Special.Luke?.Phase1ObjDestroyThresholds;
        if (thresholds is { IsDefaultOrEmpty: false } t && t.Length >= 9)
        {
            for (int row = 0; row + 2 < t.Length; row += 3)
            {
                if (total >= t[row + 1] && total <= t[row + 2])
                    return t[row];
            }
            if (total > t[^1]) return t[^3];
        }
        return total >= 11 ? 2 : total >= 6 ? 1 : 0;
    }

    public static bool AllowsPartyDungeonSelection(
        StageProgram program,
        StageExecutionState stage,
        LukeDomainSnapshot? domain,
        ImmutableArray<LocalSharedRaidParty> parties,
        ImmutableDictionary<Guid, LocalRaidSharedRun> runs,
        ImmutableHashSet<LocalPlayerIdentity> retiredBindings,
        ImmutableDictionary<string, LocalRaidDisconnectedMember> disconnected,
        Guid partyId,
        uint dungeonId)
    {
        if (stage.Scope is not { RaidType: 1, StageIndex: 1 } || domain is null)
            return true;

        var decl = program.Stages.Single(s => s.WireIndex == 1).Dungeons.SingleOrDefault(d => (uint)d.Id.Value == dungeonId);
        if (decl?.LockoutType is not { TypeRaw: 4 or 5 } lockout)
            return true;

        if (!domain.PartyLockouts.TryGetValue(partyId, out int existing) || existing == lockout.TypeRaw)
            return true;

        // Solo or reduced-party safeguard: only enforce cross-route lockout when at least
        // one other active party can still cover the opposite branch (not locked to 'existing').
        bool otherCanCover = parties.Any(p =>
            p.PartyId != partyId
            && p.Members.Any(m => !retiredBindings.Contains(m.Identity) && !disconnected.ContainsKey(m.Identity.Account))
            && (!domain.PartyLockouts.TryGetValue(p.PartyId, out int otherLock) || otherLock == lockout.TypeRaw));

        return !otherCanCover;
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
        if (stage.Scope.RaidType != 1)
            return false;

        if (stage.Scope.StageIndex == 0 && run.Prepared.Dungeon is 5054 or 5055 or 5056)
        {
            int expectedKey = run.Prepared.Dungeon == 5054 ? 117 : run.Prepared.Dungeon == 5055 ? 118 : 119;
            if (key == expectedKey && (mode == 1 && value == 1 || mode == 0 && value >= 1))
            {
                int current = stage.Symbols.GetValueOrDefault(expectedKey);
                int next = Math.Min(5, mode == 1 ? current + 1 : Math.Max(current, (int)Math.Min(value, 5U)));
                newStageSymbolKey = expectedKey;
                newStageSymbolValue = next;
                return true;
            }
            if (key == 68 && run.Prepared.Dungeon == 5055 && mode == 2)
            {
                nativeBonusSymbol = (68, Math.Max(0, stage.Symbols.GetValueOrDefault(68)));
                return true;
            }
        }

        if (stage.Scope.StageIndex == 1)
        {
            if (key is 109 or 110 or 111 or 112 or 113 or 114 or 115 or 116 && mode == 0 && value <= 1)
            {
                nativeBonusSymbol = (checked((int)key), checked((int)value));
                return true;
            }
        }
        return false;
    }
}
