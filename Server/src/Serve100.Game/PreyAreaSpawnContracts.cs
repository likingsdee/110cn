using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class PreyAreaSpawnException(string code,string message) : Exception(message)
{ public string Code {get;}=code; }
public enum PreyAreaRole { Defence,Garden,MagicTower,Sanctuary,BigGarden,Boss,Undeclared,Normal }
public sealed record PreyAreaDungeon(StageDungeonId Id,string? DeclaredTypeRaw,PreyAreaRole Role,
    int NativeTypeRaw,int? RateRaw,StageSymbol HpSymbol,int InitialHp,StageDungeonState InitialState,int PartyMax)
{public int? SingleType {get;init;}}
public sealed class PreyAreaSpawnDefinition
{
    internal PreyAreaSpawnDefinition(StageProgram program,string identity,
        ImmutableDictionary<byte,ImmutableArray<PreyAreaDungeon>> dungeons,ImmutableDictionary<int,int> phase2)
    {Program=program;Identity=identity;Dungeons=dungeons;Phase2Areas=phase2;SourceIdentity=StageRuntimeKernel.SourceIdentity(program);}
    internal StageProgram Program {get;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public ImmutableDictionary<byte,ImmutableArray<PreyAreaDungeon>> Dungeons {get;}
    public ImmutableDictionary<int,int> Phase2Areas {get;}
    public static PreyAreaSpawnDefinition Freeze(StageProgram program,PreyDungeonTypeBindings types)
        =>PreyAreaSpawnEngine.Freeze(program,types);
    public bool CanPlan(StageAction action)=>PreyAreaSpawnEngine.CanPlan(this,action);
}
public sealed class PreyAreaSpawnPolicy
{
    internal PreyAreaSpawnPolicy(long frequency,int emptyType,int maximumOperations,string identity)
    {TimestampFrequency=frequency;EmptyAreaTypeRaw=emptyType;MaximumOperations=maximumOperations;Identity=identity;}
    public long TimestampFrequency {get;}
    // Explicit local empty-area projection, separate from verified DungeonInfo TYPE.
    public int EmptyAreaTypeRaw {get;}
    public int MaximumOperations {get;}
    public string Identity {get;}
    public static PreyAreaSpawnPolicy LocalV1(long timestampFrequency,int emptyAreaTypeRaw,int maximumOperations=8192)
        =>PreyAreaSpawnEngine.Policy(timestampFrequency,emptyAreaTypeRaw,maximumOperations);
}
public readonly record struct PreyAreaSpawnMoment(long Tick,long UnixSeconds);
public sealed record PreyAreaSlot(int Dungeon,int TypeRaw);
public sealed record PreyAreaReservation(int Dungeon,int TargetArea,long DueTick,int DeadlineUnixSeconds);
public sealed record PreyAreaOperationReceipt(long ExpectedVersion,string InputIdentity);
// Internal owner facts, never authentication or a fabricated party count.
public sealed record PreyAreaRunBinding(int Area,StageDungeonId Dungeon,Guid PartyId,Guid RunId,
    ImmutableArray<ushort> Members);
public sealed record PreyAreaPlacementHold(PreyAreaRunBinding Run,Guid EvidenceId);
public sealed record PreyAreaPresence(StageExecutionScope Scope,long Version,ImmutableArray<PreyAreaRunBinding> Runs)
{public ImmutableArray<PreyAreaPlacementHold> PlacementHolds {get;init;}=[];}
public sealed record PreyAreaSpawnSnapshot(StageExecutionScope Scope,long Version,string DefinitionIdentity,
    string PolicyIdentity,ulong OwnerSeed,ulong DrawCounter,ImmutableArray<ushort> Members,
    ImmutableDictionary<int,PreyAreaSlot> Areas,ImmutableDictionary<int,PreyAreaReservation> Reservations,
    long LastTick,long LastUnixSeconds,long LastStageVersion,long LastPresenceVersion,string LastPresenceIdentity,
    ImmutableDictionary<Guid,PreyAreaOperationReceipt> Receipts)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
}
public abstract record PreyAreaSpawnCommand {private protected PreyAreaSpawnCommand() { }}
public sealed record PreyAreaReserve(StagePreyReserveSpawn Action) : PreyAreaSpawnCommand;
public sealed record PreyAreaSpawn(StagePreySpawn Action) : PreyAreaSpawnCommand;
public sealed record PreyAreaProjectionWrite(StageSetSymbol Action) : PreyAreaSpawnCommand;
public sealed record PreyAreaObservePresence(PreyAreaPresence Before,Guid EvidenceId) : PreyAreaSpawnCommand;
// Owner-qualified facts are internal inputs, not authentication or client death reports.
public enum PreyAreaRunEndKind { Cleared,GaveUp,Failed }
public enum PreyAreaTerminalProtection { Release,Retain }
public sealed class PreyAreaRunEndProof(StageExecutionScope scope,Guid evidenceId,long stageVersion,
    PreyAreaRunEndKind kind,PreyAreaRunBinding run,PreyAreaPresence before,PreyAreaTerminalProtection protection)
{
    public StageExecutionScope Scope {get;}=scope;public Guid EvidenceId {get;}=evidenceId;
    public long StageVersion {get;}=stageVersion;public PreyAreaRunEndKind Kind {get;}=kind;
    public PreyAreaRunBinding Run {get;}=run;public PreyAreaPresence Before {get;}=before;
    public PreyAreaTerminalProtection Protection {get;}=protection;
}
public sealed record PreyAreaRunEnded(PreyAreaRunEndKind Kind,Guid PartyId,Guid RunId) : PreyAreaSpawnCommand
{
    public PreyAreaRunEndProof? Proof {get;init;}
    public PreyAreaRunEnded(PreyAreaRunEndProof proof):this(proof.Kind,proof.Run.PartyId,proof.Run.RunId){Proof=proof;}
}
public sealed record PreyAreaRunOutcome(StageExecutionScope Scope,Guid EvidenceId,long StageVersion,
    PreyAreaRunEndKind Kind,PreyAreaRunBinding Run,PreyAreaTerminalProtection Protection);
public sealed class PreyAreaSpawnInput(StageExecutionScope scope,long expectedVersion,Guid operationId,ulong ownerSeed,
    StageDomainPlanningContext context,PreyAreaPresence presence,PreyAreaSpawnMoment moment,PreyAreaSpawnCommand command)
{
    public StageExecutionScope Scope {get;}=scope;public long ExpectedVersion {get;}=expectedVersion;
    public Guid OperationId {get;}=operationId;public ulong OwnerSeed {get;}=ownerSeed;
    public StageDomainPlanningContext Context {get;}=context;public PreyAreaPresence Presence {get;}=presence;
    public PreyAreaSpawnMoment Moment {get;}=moment;public PreyAreaSpawnCommand Command {get;}=command;
}
public sealed record PreyAreaSymbolDelta(StageSymbol Symbol,int Before,int After);
public sealed record PreyAreaDungeonDelta(StageDungeonId Dungeon,StageSymbol HpSymbol,int HpBefore,int HpAfter,
    StageDungeonState StateBefore,StageDungeonState StateAfter,string Reason);
public sealed record PreyAreaPlacementDelta(int Area,PreyAreaSlot Before,PreyAreaSlot After,string Reason);
public sealed record PreyAreaSpawnPlan(PreyAreaSpawnSnapshot After,ImmutableArray<PreyAreaSymbolDelta> Symbols,
    ImmutableArray<PreyAreaDungeonDelta> Dungeons,ImmutableArray<PreyAreaPlacementDelta> Areas,bool Replay)
{public bool RuntimeReady=>false;public PreyAreaRunOutcome? Outcome {get;init;}}
public static class PreyAreaSpawnPlanner
{
    public static PreyAreaSpawnPlan Initialize(PreyAreaSpawnDefinition definition,StageExecutionScope scope,ulong ownerSeed,
        ImmutableArray<ushort> members,StageDomainPlanningContext context,PreyAreaPresence presence,
        PreyAreaSpawnMoment moment,PreyAreaSpawnPolicy policy,CancellationToken token=default)
        =>PreyAreaSpawnEngine.Initialize(definition,scope,ownerSeed,members,context,presence,moment,policy,token);
    public static PreyAreaSpawnPlan Plan(PreyAreaSpawnDefinition definition,PreyAreaSpawnSnapshot before,
        PreyAreaSpawnInput input,PreyAreaSpawnPolicy policy,CancellationToken token=default)
        =>PreyAreaSpawnEngine.Plan(definition,before,input,policy,token);
}
