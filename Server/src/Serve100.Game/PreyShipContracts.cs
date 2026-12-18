using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class PreyShipException(string code,string message) : Exception(message)
{ public string Code { get; }=code; }

// These are explicit local-server policies, not a recovered native VM.
public sealed record PreyShipPolicy(string Identity,long TimestampFrequency,long MaximumElapsedTicks)
{
    public static PreyShipPolicy LocalPerSecondRingV1(long timestampFrequency,long maximumElapsedSeconds=3600)
    {
        if(timestampFrequency is <=0 or >1_000_000_000||maximumElapsedSeconds is <=0 or >86400)
            throw new PreyShipException("InvalidPolicy","Explicit frequency must be1..1e9 and catchup seconds1..86400.");
        long maximum=checked(timestampFrequency*maximumElapsedSeconds);
        return new(PreyShipIdentity.Policy(timestampFrequency,maximum),timestampFrequency,maximum);
    }
}
public sealed class PreyShipDefinition
{
    internal PreyShipDefinition(string sourceIdentity,string identity,StagePreyShipConfiguration configuration)
    { SourceIdentity=sourceIdentity;Identity=identity;Configuration=configuration; }
    public string SourceIdentity { get; }
    public string Identity { get; }
    public StagePreyShipConfiguration Configuration { get; }
    public static PreyShipDefinition Freeze(StageProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var configuration=program.Special.PreyShip;
        if(program.RaidType!=3||program.Common.PhaseMax!=2||program.Stages.IsDefault||program.Stages.Length!=2
            ||!program.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(new byte[]{0,1})
            ||configuration is null||configuration.MaxHpRaw<=6000||configuration.HpDecreaseRaw.IsDefault
            ||configuration.HpDecreaseRaw.Length!=2||configuration.HpDecreaseRaw.Any(v=>v<0)
            ||configuration.ArmorLevelHpBoundaryRaw.IsDefault
            ||!configuration.ArmorLevelHpBoundaryRaw.SequenceEqual(new[]{6000,2000}))
            throw new PreyShipException("InvalidConfiguration","Requires typed ordinary Prey two-stage configuration and local armor boundaries6000/2000.");
        foreach(var (key,name) in new (int,string)[]{(201,"SLENIKON HP"),(202,"SLENIKON SPEED"),(203,"SLENIKON FROM AREA"),(204,"SLENIKON TO AREA"),(205,"SLENIKON ARRIVAL TIME"),(206,"SLENIKON INVINCIBILITY"),(207,"SLENIKON ARMOR LEVEL")})
            if(!program.Symbols.TryGetValue(name,out var symbol)||symbol.Key!=key||symbol.Name!=name)
                throw new PreyShipException("InvalidConfiguration","Reserved symbol binding differs from the frozen client contract.");
        var source=program.Source;
        static bool Hash(string value)=>value.Length==64&&value.All(Uri.IsHexDigit);
        if(string.IsNullOrWhiteSpace(source.RulePath)||string.IsNullOrWhiteSpace(source.SymbolPath)
            ||!Hash(source.RuleEntrySha256)||!Hash(source.RuleTextUtf8Sha256)
            ||!Hash(source.SymbolEntrySha256)||!Hash(source.SymbolTextUtf8Sha256)
            ||program.Stages.Any(s=>!Hash(s.Source.NormalizedLfUtf8Sha256)))
            throw new PreyShipException("InvalidConfiguration","A complete immutable source identity is required.");
        string sourceIdentity=PreyShipIdentity.Program(program);
        return new(sourceIdentity,PreyShipIdentity.Definition(sourceIdentity,configuration),configuration);
    }
}
public readonly record struct PreyShipMoment(long MonotonicTick,long UnixSeconds);
public enum PreyShipHpSeed { Maximum, RetainSupplied }
public sealed record PreyShipInitialization(bool Invincible,PreyShipHpSeed HpSeed,int? RetainedHp=null);
public sealed record PreyShipSnapshot(StageExecutionScope Scope,long Version,string DefinitionIdentity,
    string PolicyIdentity,long TimestampFrequency,int Hp,int FromArea,int ToArea,long ArrivalUnixSeconds,
    long LastMonotonicTick,long LastUnixSeconds,long DamageRemainder,bool Invincible,int ArmorRaw)
{ public byte StageIndex=>Scope.StageIndex; }
public abstract record PreyShipCommand { private protected PreyShipCommand() { } }
public sealed record PreyShipClock : PreyShipCommand;
public sealed record PreyShipSlenikon : PreyShipCommand;
public sealed record PreyShipSetInvincible(bool Value) : PreyShipCommand;
// Input envelopes cannot be rebound with record `with` after owner validation.
public sealed class PreyShipInput(StageExecutionScope scope,long expectedVersion,PreyShipMoment moment,
    PreyShipCommand command,ImmutableDictionary<int,int>? currentStageSymbols=null)
{
    public StageExecutionScope Scope { get; }=scope;
    public long ExpectedVersion { get; }=expectedVersion;
    public PreyShipMoment Moment { get; }=moment;
    public PreyShipCommand Command { get; }=command;
    public ImmutableDictionary<int,int> CurrentStageSymbols { get; }=currentStageSymbols??ImmutableDictionary<int,int>.Empty;
}
public sealed record PreyShipSymbolDelta(int Key,int? Before,int After);
public enum PreyShipFailureReason { HpDepleted }
public sealed record PreyShipFailure(StageExecutionScope Scope,PreyShipFailureReason Reason);
public sealed record PreyShipPlan(PreyShipSnapshot After,ImmutableArray<PreyShipSymbolDelta> Deltas,
    PreyShipFailure? Failure,bool DuplicateClock)
{ public bool RuntimeReady=>false; }
