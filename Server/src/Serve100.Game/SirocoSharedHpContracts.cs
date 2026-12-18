using System.Collections.Immutable;
namespace Serve100.Game;

public sealed class SirocoSharedHpException(string code,string message):Exception(message)
{public string Code{get;}=code;}
public sealed record SirocoSharedHpSourceWrite(int RuleOrdinal,int ActionOrdinal,StageAction Action);
public sealed class SirocoSharedHpDefinition
{
    internal SirocoSharedHpDefinition(StageProgram program,SirocoBossFormSourceBindings forms,string identity,
        ImmutableArray<SirocoSharedHpSourceWrite> writes,ImmutableArray<StageSharedHpBinding> bindings)
    {Program=program;Forms=forms;Identity=identity;Writes=writes;Bindings=bindings;SourceIdentity=StageRuntimeKernel.SourceIdentity(program);}
    internal StageProgram Program{get;}public SirocoBossFormSourceBindings Forms{get;}
    public string Identity{get;}public string SourceIdentity{get;}
    public ImmutableArray<SirocoSharedHpSourceWrite> Writes{get;}public ImmutableArray<StageSharedHpBinding> Bindings{get;}
    public bool CanPlan(StageAction action)=>Writes.Any(w=>w.Action==action);
    public static SirocoSharedHpDefinition Freeze(StageProgram program,SirocoBossFormSourceBindings forms)=>SirocoSharedHpKernel.Freeze(program,forms);
}
public sealed class SirocoSharedHpPolicy
{
    private SirocoSharedHpPolicy(long frequency,int maximum,bool nativeController=false){Frequency=frequency;MaximumOperations=maximum;NativeController=nativeController;}
    public long Frequency{get;}public int MaximumOperations{get;}
    public bool NativeController{get;}
    public string Identity=>$"SourceExactOrderedAggregateV1/ClientDelegatedBoundCurrentOffsetMode0V1/OwnerSequenceV1/{Frequency}/{MaximumOperations}"+(NativeController?"/SharedNativePreparedControllerMode0V1":"");
    public static SirocoSharedHpPolicy LocalDelegatedV1(long frequency,int maximumOperations=8192)
    {if(frequency is <1 or >1_000_000_000||maximumOperations is <1 or >65536)throw new SirocoSharedHpException("InvalidPolicy","Finite frequency and history required.");return new(frequency,maximumOperations);}
    public static SirocoSharedHpPolicy SharedNativePreparedControllerMode0V1(long frequency,int maximumOperations=8192)
    {_=LocalDelegatedV1(frequency,maximumOperations);return new(frequency,maximumOperations,true);}
}
public readonly record struct SirocoSharedHpMoment(long Tick,long UnixSeconds);
// C654 contains no form actor key. This proves a prepared controller/current source assignment, never a dynamic form birth.
public sealed record SirocoSharedHpNativeController(ushort ActorKey,uint ControllerCode,string DungeonSourceHash,string LayoutHash,
    SirocoBossResourceEvidence ProcSource,SirocoBossFormSourceBinding ExpectedForm);
// Internal owner API: the caller must authenticate these actual run/actor facts
// against the real registry. This record is not wire input or authentication.
public sealed record SirocoSharedHpRun(Guid PartyId,Guid RunId,long RunVersion,ushort Reporter,
    ImmutableArray<ushort> Members,StageDungeonId Dungeon,ushort ActorKey,int MonsterIndex,int FormType,
    string FormBindingsIdentity,bool Active)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SirocoSharedHpNativeController? NativeController {get;init;}
}
public sealed record SirocoSharedHpFrame(StageExecutionScope Scope,long StageVersion,SirocoSharedHpMoment Moment,
    ImmutableArray<ushort> Members,ImmutableDictionary<int,int> Symbols,ImmutableDictionary<StageDungeonId,StageDungeonState> Dungeons);
public sealed record SirocoSharedHpReport(byte Mode,uint Key,uint CurrentOffset,long OwnerSequence,long ResetGeneration,SirocoSharedHpRun Run);
public sealed record SirocoSharedHpStream(long ResetGeneration,SirocoSharedHpRun? Run=null,long LastSequence=0,int LastOffset=0);
public sealed record SirocoSharedHpReceipt(long ExpectedVersion,string InputIdentity);
public sealed record SirocoSharedHpSnapshot(StageExecutionScope Scope,string DefinitionIdentity,string PolicyIdentity,long Version,
    ImmutableArray<ushort> Members,ImmutableDictionary<int,int> Values,ImmutableDictionary<int,SirocoSharedHpStream> Streams,
    long LastStageVersion,SirocoSharedHpMoment LastMoment,ImmutableDictionary<Guid,SirocoSharedHpReceipt> Receipts)
{public string BindingIdentity{get;init;}=null!;}
public sealed class SirocoSharedHpInput(StageExecutionScope scope,long expectedVersion,Guid operationId,Guid evidenceId,
    string registryIdentity,SirocoSharedHpFrame frame,StageAction? action=null,StageSymbolDelta? delta=null,SirocoSharedHpReport? report=null)
{
    public StageExecutionScope Scope{get;}=scope;public long ExpectedVersion{get;}=expectedVersion;
    public Guid OperationId{get;}=operationId;public Guid EvidenceId{get;}=evidenceId;public string RegistryIdentity{get;}=registryIdentity;
    public SirocoSharedHpFrame Frame{get;}=frame;public StageAction? Action{get;}=action;public StageSymbolDelta? Delta{get;}=delta;
    public SirocoSharedHpReport? Report{get;}=report;
}
public enum SirocoSharedHpChangeKind {ScriptWrite,DelegatedOffsetReport}
// Dedicated typed synchronization of script progress/counters, never actor HP,
// damage, death, clear or asset execution. Composite owner must consume it.
public sealed record SirocoSharedHpEffect(StageExecutionScope Scope,long StageVersion,long BeforeVersion,long AfterVersion,
    Guid OperationId,Guid EvidenceId,string BindingIdentity,string DefinitionIdentity,string PolicyIdentity,string InputIdentity,
    SirocoSharedHpChangeKind Kind,StageAction? SourceAction,StageSymbolDelta Delta,SirocoSharedHpRun? Run,long ResetGeneration):StageRuntimeDomainRequest;
public sealed record SirocoSharedHpPlan(SirocoSharedHpSnapshot After,ImmutableArray<SirocoSharedHpEffect> Effects,
    StageOwnerSymbolValue? OwnerFact,bool Replay);
public static class SirocoSharedHpPlanner
{
    public static SirocoSharedHpSnapshot Create(SirocoSharedHpDefinition definition,SirocoSharedHpFrame frame,
        SirocoSharedHpPolicy policy,string registryIdentity,CancellationToken token=default)=>SirocoSharedHpKernel.Create(definition,frame,policy,registryIdentity,token);
    public static SirocoSharedHpPlan Plan(SirocoSharedHpDefinition definition,SirocoSharedHpSnapshot before,SirocoSharedHpInput input,
        SirocoSharedHpPolicy policy,CancellationToken token=default)=>SirocoSharedHpKernel.Plan(definition,before,input,policy,token);
}
