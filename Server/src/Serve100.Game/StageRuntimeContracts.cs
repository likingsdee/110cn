using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class StageRuntimeException(string code,string message) : Exception(message)
{ public string Code {get;}=code; }
public sealed record StageExecutionScope(Guid Owner,long Epoch,Guid RaidId,byte RaidType,byte StageIndex,
    long PhaseGeneration,string SourceIdentity);
public sealed record StagePendingTimer(StageTimerKey Key,int RawDuration,long DueTick,long Sequence);
public sealed record StagePendingDungeonState(StageDungeonId Dungeon,StageDungeonState State,int RawDelay,long DueTick,long Sequence);
public sealed record StageExecutionState(StageExecutionScope Scope,long Version,long ClockTick,bool Cleared,
    ImmutableDictionary<int,int> Symbols,ImmutableDictionary<StageDungeonId,StageDungeonState> Dungeons,
    ImmutableDictionary<StageTimerKey,StagePendingTimer> Timers,ImmutableArray<StagePendingDungeonState> DeferredStates,
    long NextScheduleSequence)
{
    public string? RuntimeBindingsIdentity {get;init;}
}

// These facts are an internal owner API, not wire DTOs or authentication proof.
// The future owner must verify provenance before constructing this envelope.
public abstract record StageOwnerFact {private protected StageOwnerFact() { }}
public sealed record StageActivationFact : StageOwnerFact
{
    public StageActivationFact() { }
    public StageActivationFact(LocalRaidInitializationSeed initialization)
        =>Initialization=initialization??throw new ArgumentNullException(nameof(initialization));
    public LocalRaidInitializationSeed? Initialization {get;}
}
public sealed record StageOwnerSymbolValue(StageSymbol Symbol,int Value) : StageOwnerFact;
internal sealed record StagePreyPreparationPulse(StageSymbol Symbol) : StageOwnerFact;
public sealed record StageOwnerDungeonState(StageDungeonId Dungeon,StageDungeonState State) : StageOwnerFact;
public sealed record StageOwnerDungeonOccurrence(StageDungeonEventKind Kind,StageDungeonId Dungeon) : StageOwnerFact;
public sealed record StageOwnerBossKilled(uint Monster) : StageOwnerFact;
public sealed record StageOwnerMapEntered(StageMapId Map) : StageOwnerFact;
public sealed record StageOwnerPhaseEndedFact(int PhaseValueRaw) : StageOwnerFact;
public sealed record StageOwnerAreaEventFact(StageAreaEventKind Kind,int AreaIndex) : StageOwnerFact;
public sealed record StageOwnerAreaClearedFact(int AreaIndex) : StageOwnerFact;
public sealed record StageOwnerTimerShiftFact(ImmutableDictionary<StageTimerKey,long> ShiftedDueTicks) : StageOwnerFact;
public sealed record StageClockFact : StageOwnerFact;
// Readonly properties prevent rebinding a previously proved envelope via `with`.
public sealed class StageExecutionInput
{
    public StageExecutionInput(StageExecutionScope scope,long expectedVersion,long clockTick,Guid evidenceId,StageOwnerFact fact)
    {Scope=scope;ExpectedVersion=expectedVersion;ClockTick=clockTick;EvidenceId=evidenceId;Fact=fact;}
    public StageExecutionScope Scope {get;}
    public long ExpectedVersion {get;}
    public long ClockTick {get;}
    public Guid EvidenceId {get;}
    public StageOwnerFact Fact {get;}
}

public interface IStageRuntimeClockUnits
{
    string Identity {get;}
    // Pure coverage check for the complete immutable program, including
    // future phases. No implicit approval for an unrelated source.
    bool AppliesTo(StageProgram program);
    bool SupportsTimer(StageTimerFamily family);
    bool SupportsDeferredState {get;}
    long TimerDelayTicks(StageTimerKey key,int rawDuration);
    long DungeonStateDelayTicks(StageDungeonId dungeon,int rawDelay);
}
public sealed record StageSymbolDelta(StageSymbol Symbol,int Before,int After);
public sealed record StageDomainPlanningContext(StageExecutionScope Scope,long InputVersion,long ClockTick,
    ImmutableDictionary<int,int> Symbols,ImmutableDictionary<StageDungeonId,StageDungeonState> Dungeons,
    StageSymbolDelta? SymbolDelta)
{
    // A persistent prefix: later planning observes earlier effects without
    // changing online domain objects or copying the entire prefix per action.
    public ImmutableList<StageRuntimeDomainRequest> PlannedDomainRequests {get;init;}=ImmutableList<StageRuntimeDomainRequest>.Empty;
}
public abstract record StageRuntimeRequest {private protected StageRuntimeRequest() { }}
// Concrete external effects must be implemented by a real domain planner. There
// is deliberately no generic "log/ignore unknown action" request implementation.
public abstract record StageRuntimeDomainRequest : StageRuntimeRequest;
// An explicit binding classification for proved storage-only control symbols.
// This is not a valid substitute for boss death, HP, kick or any domain effect.
public sealed record StageStorageOnlySymbolRequest(StageSymbol Symbol,int Before,int After,string BindingIdentity) : StageRuntimeDomainRequest;
// A registered domain action may feed a validated calculated value back
// into this same ordered VM plan. It is not an owner/client authority grant.
public sealed record StageDomainSymbolValueRequest(StageSymbol Symbol,int Before,int After,string BindingIdentity) : StageRuntimeDomainRequest;
public sealed record StageSymbolChangedRequest(StageSymbol Symbol,int Before,int After) : StageRuntimeRequest;
// An executed explicit zero write records a previously missing key without
// fabricating a 0->0 change event or client notice. Reads never create presence.
public sealed record StageSymbolPresenceRecordedRequest(StageSymbol Symbol,int Value) : StageRuntimeRequest;
public sealed record StageDomainDungeonStateValueRequest(StageDungeonId Dungeon,StageDungeonState Before,StageDungeonState After,string BindingIdentity) : StageRuntimeDomainRequest;
public sealed record StageDungeonStateChangedRequest(StageDungeonId Dungeon,StageDungeonState Before,StageDungeonState After) : StageRuntimeRequest;
public sealed record StageTimerScheduledRequest(StagePendingTimer Timer) : StageRuntimeRequest;
public sealed record StageTimerResetRequest(StageTimerKey Key) : StageRuntimeRequest;
public interface IStageFiendwarDomainEffect
{
    ImmutableArray<int> ChangedAreas { get; }
    ImmutableArray<StageTimerKey> DroppedTimers { get; }
    bool FailFiendwar { get; }
}
public sealed record StageDungeonStateReservedRequest(StagePendingDungeonState Reservation) : StageRuntimeRequest;
public sealed record StagePhaseClearedRequest : StageRuntimeRequest;
public interface IStageRuntimeDomainPlanner
{
    string Identity {get;}
    bool CoversMechanic(StageMechanic mechanic);
    bool CanPlan(StageAction action);
    bool SupportsDungeonTypeCounts {get;}
    int DungeonTypeInCount(StageDomainPlanningContext context,string type,CancellationToken token);
    // Must be pure, bounded planning over already-verified domain snapshots.
    // The owner materializes these effects in its existing prepared transaction.
    ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext context,StageAction action,CancellationToken token);
    string? AreaStateRaw(StageDomainPlanningContext context,int areaIndex,CancellationToken token)=>null;
    // The clock adapter validates the exact declaration before any domain-specific adjustment.
    long ScheduleDelayTicks(StageAction action,long declaredTicks)=>declaredTicks;
    bool ShouldDeferTimer(StageTimerKey key,long clockTick)=>false;
}
public sealed record StageRuntimeDependencies(IStageRuntimeDomainPlanner? Domain,IStageRuntimeClockUnits? ClockUnits,
    ImmutableHashSet<StageMechanic> AuthoritativeInputs);
public sealed record StageRuntimePreflight(ImmutableArray<string> Missing)
{public bool Ready=>Missing.IsEmpty;}
public sealed record StageRuntimeLimits(int MaximumEvents=1024,int MaximumActions=8192,int MaximumTimers=256,
    int MaximumDeferredStates=256,int MaximumRequests=16384);
public sealed record StageActionExecution(int EventOrdinal,int RuleOrdinal,int ActionOrdinal,StageAction Action);
public sealed record StageExecutionPlan(StageExecutionScope Scope,long ExpectedVersion,Guid EvidenceId,string DependenciesIdentity,
    StageExecutionState After,ImmutableArray<StageRuntimeRequest> OrderedRequests,ImmutableArray<StageActionExecution> Actions,
    int ProcessedEvents,bool IgnoredAfterClear);
