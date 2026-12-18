using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidSharedEndReason { Completed,PhaseTimeLimit,TotalTimeLimit,ShipDepleted,AllMembersExited }
public abstract record LocalRaidSharedSourceEffect(StageExecutionScope Scope,Guid EvidenceId);
public sealed record LocalRaidSharedNativeSymbolEffect(StageExecutionScope Scope,Guid EvidenceId,StageSymbol Symbol,int Before,int After,
    ImmutableArray<LocalRaidSharedRunFence> Targets,bool Reassert):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedKickEffect(StageExecutionScope Scope,Guid EvidenceId,StageDungeonId Dungeon,StageKickPolicy Policy,
    ImmutableArray<LocalRaidSharedRunFence> Targets):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPatternEffect(StageExecutionScope Scope,Guid EvidenceId,OzmaDomainEffect Pattern,
    ImmutableArray<LocalRaidSharedRunFence> Targets):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPhaseEffect(StageExecutionScope Scope,Guid EvidenceId,byte? NextStage,long AtTick)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedEndedEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedEndReason Reason)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedReturnEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedRunFence Run,
    LocalRaidSharedAdmissionIdentity Member,string Reason,long AtTick):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPlayerDeathEffect(StageExecutionScope Scope,Guid EvidenceId,LocalRaidSharedRunFence Run,
    LocalRaidSharedAdmissionIdentity Member,long DeathAtTick,uint DeathCycle,string SourceReason):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedVmStepEffect(StageExecutionScope Scope,Guid EvidenceId,StageExecutionPlan Plan)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedPreyDebuffEffect(StageExecutionScope Scope,Guid EvidenceId,StageSymbol Trigger,
    int PatternSuccessRaw,int ClearDebuffRaw,int ClearDurationMilliseconds,ImmutableArray<LocalRaidSharedRunFence> Targets)
    :LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedSanityCoinEffect(StageExecutionScope Scope,Guid EvidenceId,Guid ClaimId,ushort Member,
    int SourceAmount,OzmaSanityMember Before,OzmaSanityMember After):LocalRaidSharedSourceEffect(Scope,EvidenceId);
public sealed record LocalRaidSharedSourceSnapshot(StageExecutionScope Scope,long Version,long PhaseStartedAtTick,long PhaseDeadlineTick,
    long? TotalDeadlineTick,long? NextPhaseAtTick,OzmaDomainSnapshot? OzmaDomain,
    ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>> RunPatterns)
{
    public long? StartAtTick {get;init;}
    public bool PreparationStarted {get;init;}
    public ImmutableHashSet<Guid> RevivalSanityReceipts {get;init;}=ImmutableHashSet<Guid>.Empty;
    public ImmutableDictionary<string,long> MemberRetryUntilTicks {get;init;}=ImmutableDictionary<string,long>.Empty;
}
public sealed record LocalRaidSharedRunSourceState(long Version,ImmutableDictionary<int,int> NativeSymbols,
    ImmutableArray<OzmaDomainEffect> Patterns);
public sealed record LocalRaidSharedSourceMaterialization(StageExecutionState Stage,LocalRaidMechanicsSnapshot Mechanics,
    ImmutableDictionary<Guid,LocalRaidSharedRun> Runs,LocalRaidSharedRuntimePhase Phase,ImmutableArray<LocalRaidSharedSourceEffect> Effects);

// The concrete planner issues these only for a frozen declared action and its exact VM prefix.
public sealed record LocalRaidSharedScriptEffect(StageExecutionScope Scope,long StageVersion,Guid EvidenceId,string BindingIdentity,
    int PrefixOrdinal,StageAction SourceAction,StageSymbolDelta Delta):StageRuntimeDomainRequest
{internal LocalRaidMechanicsPlanner? Issuer {get;init;} internal StageSymbolDelta? IssuedDelta {get;init;} internal StageAction? IssuedAction {get;init;}}
public sealed record LocalRaidSharedKickRequest(StageExecutionScope Scope,long StageVersion,Guid EvidenceId,string BindingIdentity,
    int PrefixOrdinal,StageKickDungeon SourceAction):StageRuntimeDomainRequest
{internal LocalRaidMechanicsPlanner? Issuer {get;init;} internal StageKickDungeon? IssuedAction {get;init;}}
public sealed record LocalRaidSharedOzmaRequest(StageExecutionScope Scope,long StageVersion,Guid EvidenceId,string BindingIdentity,
    int PrefixOrdinal,OzmaDomainSnapshot Before,OzmaDomainInput Input,OzmaDomainPlan Plan):StageRuntimeDomainRequest
{internal LocalRaidMechanicsPlanner? Issuer {get;init;} internal OzmaDomainInput? IssuedInput {get;init;} internal OzmaDomainPlan? IssuedPlan {get;init;}}
