using System.Collections.Immutable;
namespace Serve100.Game;

public sealed class OzmaDomainException(string code,string message):Exception(message)
{public string Code{get;}=code;}
public sealed record OzmaEnterDeclaration(StageDungeonId Dungeon,StageMapId Map,StageSourceSpan Source);
public sealed record OzmaMoveDeclaration(StageMapId Map,int RawGate,StageSourceSpan Source);
public sealed class OzmaDomainDefinition
{
    internal OzmaDomainDefinition(StageProgram p,string identity,ImmutableArray<StageAction> actions,
        ImmutableArray<OzmaEnterDeclaration> enter,ImmutableArray<OzmaMoveDeclaration> move)
    {Program=p;Identity=identity;SourceIdentity=StageRuntimeKernel.SourceIdentity(p);Actions=actions;Enter=enter;Move=move;}
    internal StageProgram Program{get;}
    public string Identity{get;}public string SourceIdentity{get;}
    public ImmutableArray<StageAction> Actions{get;}
    public ImmutableArray<OzmaEnterDeclaration> Enter{get;}public ImmutableArray<OzmaMoveDeclaration> Move{get;}
    public ImmutableArray<StageRawRow> EnterRaw=>Program.Special.OzmaCheckEnterDungeonRaw;
    public ImmutableArray<StageRawRow> MoveRaw=>Program.Special.OzmaCheckMoveMapRaw;
    public static OzmaDomainDefinition Freeze(StageProgram program)=>OzmaDomainKernel.Freeze(program);
}
public sealed class OzmaDomainPolicy
{
    private OzmaDomainPolicy(long frequency,int limit,bool nativePartyIndices=false,bool nativeLastPattern=false)
    {TimestampFrequency=frequency;MaximumOperations=limit;NativePartyIndices=nativePartyIndices;NativeLastPattern=nativeLastPattern;}
    public long TimestampFrequency{get;}public int MaximumOperations{get;}
    public bool NativePartyIndices{get;}
    public bool NativeLastPattern{get;}
    public string Identity=>$"LocalThreeRegisteredDamageSumV1/RegisteredRunSha256ModuloV1/CounterPairedClockV1/LastOncePerPhaseV1/{TimestampFrequency}/{MaximumOperations}"+(NativePartyIndices?"/NativeRosterGroupIndexV1":"")+(NativeLastPattern?"/SharedNativeLastPatternV1":"");
    public static OzmaDomainPolicy LocalV1(long frequency,int maximumOperations=8192)
    {if(frequency is <=0 or >1_000_000_000||maximumOperations is <1 or >65536)throw new OzmaDomainException("InvalidPolicy","Explicit bounded frequency/history required.");return new(frequency,maximumOperations);}
    public static OzmaDomainPolicy SharedNativeV1(long frequency,int maximumOperations=8192)
    {_=LocalV1(frequency,maximumOperations);return new(frequency,maximumOperations,true);}
    public static OzmaDomainPolicy SharedNativeLastPatternV1(long frequency,int maximumOperations=8192)
    {_=LocalV1(frequency,maximumOperations);return new(frequency,maximumOperations,true,true);}
}
public readonly record struct OzmaDomainMoment(long Tick,long UnixSeconds);
// Eligibility must come from the real registered run/actor owner, not the client.
public sealed record OzmaRegisteredRun(Guid PartyId,Guid RunId,long Version,StageDungeonId Dungeon,
    ImmutableArray<ushort> Members,bool EligibleForBossPattern)
{
    // Native raidPartyIndex() reads the actual current N578 member's byte+35 (GroupNumber), not the channel party ushort index.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte? NativePartyIndex {get;init;}
}
public sealed record OzmaDomainFrame(StageExecutionScope Scope,long StageVersion,long PresenceVersion,Guid EvidenceId,
    OzmaDomainMoment Moment,ImmutableArray<ushort> Members,ImmutableArray<OzmaRegisteredRun> Runs,
    ImmutableDictionary<int,int> VmSymbols);
public sealed record OzmaDomainReceipt(long ExpectedVersion,string InputIdentity,OzmaDomainKind Kind);
public enum OzmaDomainKind {PatternHpRecomputed,EmblemSelected,CounterStarted,LastPatternStarted}
public sealed record OzmaDomainSnapshot(StageExecutionScope Scope,string DefinitionIdentity,string PolicyIdentity,
    long Version,ulong OwnerSeed,ulong DrawCounter,ImmutableArray<ushort> Members,long LastStageVersion,
    long LastPresenceVersion,string LastPresenceIdentity,OzmaDomainMoment LastMoment,bool LastPatternStarted,
    OzmaDomainMoment? CounterStartedAt,long? EmblemArmedStageVersion,ImmutableDictionary<Guid,OzmaDomainReceipt> Receipts)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LastNativePatternKey {get;init;}
}
public sealed class OzmaDomainInput(StageExecutionScope scope,long expectedVersion,Guid operationId,Guid evidenceId,
    ulong ownerSeed,StageAction action,OzmaDomainFrame frame)
{
    public StageExecutionScope Scope{get;}=scope;public long ExpectedVersion{get;}=expectedVersion;
    public Guid OperationId{get;}=operationId;public Guid EvidenceId{get;}=evidenceId;
    public ulong OwnerSeed{get;}=ownerSeed;public StageAction Action{get;}=action;public OzmaDomainFrame Frame{get;}=frame;
}
public sealed record OzmaDomainSymbolChange(StageSymbol Symbol,int Before,int After);
// Real owner must prepare/validate all these target run versions and consume the
// intent idempotently before publishing the associated VM/image transaction.
public sealed record OzmaDomainEffect(StageExecutionScope Scope,string DefinitionIdentity,string PolicyIdentity,
    long StageVersion,long PresenceVersion,Guid EvidenceId,Guid OperationId,StageSourceSpan Source,
    string FrameIdentity,OzmaDomainKind Kind,ImmutableArray<OzmaRegisteredRun> Targets,OzmaDomainMoment Moment,
    int? CalculatedPatternHp):StageRuntimeDomainRequest
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? NativePatternKey {get;init;}
}
public sealed record OzmaDomainPlan(OzmaDomainSnapshot After,ImmutableArray<OzmaDomainSymbolChange> Changes,
    ImmutableArray<OzmaDomainEffect> Effects,bool Replay)
{public bool RuntimeReady=>false;}
public static class OzmaDomainPlanner
{
    public static OzmaDomainSnapshot Create(OzmaDomainDefinition d,OzmaDomainFrame frame,ulong seed,OzmaDomainPolicy policy,CancellationToken token=default)
        =>OzmaDomainKernel.Create(d,frame,seed,policy,token);
    public static OzmaDomainPlan Plan(OzmaDomainDefinition d,OzmaDomainSnapshot before,OzmaDomainInput input,
        OzmaDomainPolicy policy,CancellationToken token=default)=>OzmaDomainKernel.Plan(d,before,input,policy,token);
}
