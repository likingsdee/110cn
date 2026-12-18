using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class SirocoBossFormException(string code,string message) : Exception(message)
{ public string Code {get;}=code; }

// External resource owner must verify these bytes before supplying this typed
// evidence. Game validates structure and binding, not archive contents.
public sealed record SirocoBossResourceEvidence(StageArchiveIdentity Archive,string ResourcePath,string EntrySha256);
public sealed record SirocoBossDungeonSourceBinding(StageDungeonId Dungeon,StageSymbol TypeSymbol);
public sealed record SirocoBossFormSourceBinding(int TypeValue,int MonsterIndex,
    ImmutableArray<int> PhaseShiftRaw,SirocoBossResourceEvidence MonsterSource);

// Named local policy, not recovered commercial SET/CHANGE or ORIGIN TYPE rules.
public sealed class SirocoBossFormPolicy
{
    private SirocoBossFormPolicy(bool single,int maximumOperations,int maximumDrawsPerChoice)
    {Single=single;MaximumOperations=maximumOperations;MaximumDrawsPerChoice=maximumDrawsPerChoice;}
    internal bool Single {get;}
    internal string RandomDomain=>Single?"LocalSingleFormCycleV1/Sha256CounterV1":"LocalPermutationAndRotateV1/Sha256CounterV1";
    public int MaximumOperations {get;}
    public int MaximumDrawsPerChoice {get;}
    public string Identity=>$"{RandomDomain}/{MaximumOperations}/{MaximumDrawsPerChoice}";
    public static SirocoBossFormPolicy LocalPermutationAndRotateV1(int maximumOperations=8192,int maximumDrawsPerChoice=16)
    {
        if(maximumOperations is <1 or >65536||maximumDrawsPerChoice is <1 or >64)
            throw new SirocoBossFormException("InvalidPolicy","Finite operation and draw bounds are required.");
        return new(false,maximumOperations,maximumDrawsPerChoice);
    }
    public static SirocoBossFormPolicy ForMode(LocalRaidMode mode,int maximumOperations=8192,int maximumDrawsPerChoice=16)
    {
        if(mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard))
            throw new SirocoBossFormException("InvalidPolicy","The mode has no implemented source form policy.");
        var validated=LocalPermutationAndRotateV1(maximumOperations,maximumDrawsPerChoice);
        return mode==LocalRaidMode.Guide?new(true,maximumOperations,maximumDrawsPerChoice):validated;
    }
}
public sealed record SirocoBossFormReceipt(long ExpectedVersion,string InputIdentity);
public sealed record SirocoBossFormSnapshot(StageExecutionScope Scope,string BindingsIdentity,string PolicyIdentity,
    long Version,ulong OwnerSeed,ulong PrngCounter,ImmutableDictionary<int,int> SymbolValues,
    ImmutableDictionary<Guid,SirocoBossFormReceipt> Receipts);
public sealed class SirocoBossFormInput(StageExecutionScope scope,long expectedVersion,Guid operationId,ulong ownerSeed,StageAction action)
{
    public StageExecutionScope Scope {get;}=scope;
    public long ExpectedVersion {get;}=expectedVersion;
    public Guid OperationId {get;}=operationId;
    public ulong OwnerSeed {get;}=ownerSeed;
    public StageAction Action {get;}=action;
}
public sealed record SirocoBossFormSymbolChange(StageSymbol Symbol,int? Before,int After);
public sealed record SirocoBossFormAssignment(StageDungeonId Dungeon,StageSymbol TypeSymbol,int TypeValue,
    int MonsterIndex,ImmutableArray<int> PhaseShiftRaw,SirocoBossResourceEvidence MonsterSource,
    SirocoBossResourceEvidence ProcSource);
public sealed record SirocoBossFormPlan(StageExecutionScope Scope,long ExpectedVersion,Guid OperationId,
    SirocoBossFormSnapshot After,ImmutableArray<SirocoBossFormSymbolChange> Changes,
    ImmutableArray<SirocoBossFormAssignment> Assignments,bool Replay)
{public bool RuntimeReady=>false;}
