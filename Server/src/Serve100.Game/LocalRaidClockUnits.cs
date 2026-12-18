using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>Explicit local policy: declared ordinary/raid timer durations and
/// deferred dungeon-state delays are seconds. This immutable converter creates
/// no clock, task or owner; the existing session supplies its clock frequency.</summary>
public sealed class LocalRaidClockUnits : IStageRuntimeClockUnits
{
    public const string PolicyIdentity="raid-clock-units/local-script-seconds-v1";
    private readonly StageProgram program;
    private readonly ImmutableDictionary<(StageTimerKey Key,int Duration),long> timers;
    private readonly ImmutableDictionary<(StageDungeonId Dungeon,int Delay),long> deferred;
    private LocalRaidClockUnits(StageProgram program,string source,string identity,long frequency,
        ImmutableDictionary<(StageTimerKey,int),long> timers,ImmutableDictionary<(StageDungeonId,int),long> deferred)
    {this.program=program;SourceIdentity=source;Identity=identity;TimestampFrequency=frequency;this.timers=timers;this.deferred=deferred;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public long TimestampFrequency {get;}
    public int TimerDeclarationCount=>timers.Count;
    public int DeferredDeclarationCount=>deferred.Count;
    public bool AppliesTo(StageProgram candidate)
    {
        if(ReferenceEquals(program,candidate))return true;
        try{return LocalSeconds(candidate,TimestampFrequency).Identity==Identity;}
        catch(InvalidDataException){return false;}
    }
    public bool SupportsTimer(StageTimerFamily family)=>Enum.IsDefined(family)&&timers.Keys.Any(key=>key.Key.Family==family);
    public bool SupportsDeferredState=>!deferred.IsEmpty;
    public long TimerDelayTicks(StageTimerKey key,int rawDuration)
        =>timers.TryGetValue((key,rawDuration),out long ticks)?ticks:throw Mismatch();
    public long DungeonStateDelayTicks(StageDungeonId dungeon,int rawDelay)
        =>deferred.TryGetValue((dungeon,rawDelay),out long ticks)?ticks:throw Mismatch();
    private static StageRuntimeException Mismatch()=>new("ClockUnitsMismatch","Clock conversion is not declared by this exact prepared source and local policy.");

    public static LocalRaidClockUnits LocalSeconds(StageProgram program,long timestampFrequency)
    {
        if(timestampFrequency is <=0 or >1_000_000_000||program is null||program.Source is null||program.Common is null
            ||program.RaidType is not (0 or 1 or 2 or 3 or 6 or 7)||program.Common.PhaseMax is <1 or >2||(program.RaidType==2&&program.Common.PhaseMax!=1)||program.Stages.IsDefault
            ||program.Stages.Length!=program.Common.PhaseMax||program.Stages.Any(phase=>phase is null)
            ||!program.Stages.Select(phase=>phase.WireIndex).Order().SequenceEqual(Enumerable.Range(0,program.Common.PhaseMax).Select(n=>(byte)n)))
            throw Invalid("Requires an implemented raid program and an explicit clock frequency 1..1e9.");
        var source=program.Source;
        if(string.IsNullOrWhiteSpace(source.RulePath)||string.IsNullOrWhiteSpace(source.SymbolPath)
            ||!Digest(source.RuleEntrySha256)||!Digest(source.RuleTextUtf8Sha256)
            ||!Digest(source.SymbolEntrySha256)||!Digest(source.SymbolTextUtf8Sha256)
            ||source.Archive is not {} archive||!Digest(archive.Sha256)||archive.Bytes<=0)
            throw Invalid("Clock units require their complete prepared rule, symbol and archive identity.");
        var timerRows=ImmutableDictionary.CreateBuilder<(StageTimerKey,int),long>();
        var deferredRows=ImmutableDictionary.CreateBuilder<(StageDungeonId,int),long>();
        var declarations=new List<(byte Phase,int Rule,int Ordinal,StageSourceSpan RuleSource,StageAction Action)>();
        foreach(var phase in program.Stages)
        {
            if(!Span(phase.Source,source.RulePath)||phase.Dungeons.IsDefaultOrEmpty||phase.Rules.IsDefault
                ||phase.Dungeons.Any(d=>d is null||d.Id.Value<=0)
                ||phase.Dungeons.Select(d=>d.Id).Distinct().Count()!=phase.Dungeons.Length)
                throw Invalid("Clock declarations require a valid phase and unique actual dungeon IDs.");
            var dungeons=phase.Dungeons.Select(d=>d.Id).ToHashSet();
            foreach(var rule in phase.Rules)
            {
                if(rule is null||rule.OrderedActions.IsDefault||!Inside(rule.Source,phase.Source))
                    throw Invalid("Clock declaration rule has an incomplete source span.");
                for(int ordinal=0;ordinal<rule.OrderedActions.Length;ordinal++)
                {
                    var action=rule.OrderedActions[ordinal];
                    if(action is not (StageSetTimer or StageReserveDungeonState))continue;
                    if(!Inside(action.Source,rule.Source))throw Invalid("Clock action must remain inside its original rule.");
                    switch(action)
                    {
                        case StageSetTimer timer:
                            if(!Enum.IsDefined(timer.Key.Family)||timer.DurationRaw<0)
                                throw Invalid("Unknown timer family or negative declared duration.");
                            if(timer.Key.Family==StageTimerFamily.Named&&string.IsNullOrWhiteSpace(timer.Key.Name))
                                throw Invalid("Named timer requires its declared name.");
                            timerRows[(timer.Key,timer.DurationRaw)]=checked((long)timer.DurationRaw*timestampFrequency);
                            break;
                        case StageReserveDungeonState reserve:
                            if(!dungeons.Contains(reserve.Dungeon)||reserve.DelayRaw<0||!Enum.IsDefined(reserve.State))
                                throw Invalid("Deferred state needs its actual phase dungeon and nonnegative delay.");
                            deferredRows[(reserve.Dungeon,reserve.DelayRaw)]=checked((long)reserve.DelayRaw*timestampFrequency);
                            break;
                    }
                    declarations.Add((phase.WireIndex,rule.Ordinal,ordinal,rule.Source,action));
                }
            }
        }
        string sourceIdentity=StageRuntimeKernel.SourceIdentity(program),identity;
        try
        {
            using var stream=new MemoryStream();
            using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),leaveOpen:true))
            {
                writer.Write(PolicyIdentity);writer.Write(sourceIdentity);writer.Write(timestampFrequency);
                writer.Write(source.RulePath);writer.Write(source.RuleEntrySha256);writer.Write(source.RuleTextUtf8Sha256);
                writer.Write(source.SymbolPath);writer.Write(source.SymbolEntrySha256);writer.Write(source.SymbolTextUtf8Sha256);
                writer.Write(archive.Sha256);writer.Write(archive.Bytes);writer.Write(program.Stages.Length);
                foreach(var phase in program.Stages){writer.Write(phase.WireIndex);WriteSpan(writer,phase.Source);}
                writer.Write(declarations.Count);
                foreach(var row in declarations)
                {
                    writer.Write(row.Phase);writer.Write(row.Rule);writer.Write(row.Ordinal);WriteSpan(writer,row.RuleSource);
                    if(row.Action is StageSetTimer timer)
                    {
                        writer.Write((byte)0);writer.Write((int)timer.Key.Family);writer.Write(timer.Key.RawA);
                        writer.Write(timer.Key.RawB);if(!string.IsNullOrEmpty(timer.Key.Name))writer.Write(timer.Key.Name);
                        writer.Write(timer.DurationRaw);
                    }
                    else if(row.Action is StageReserveDungeonState reserve)
                    {
                        writer.Write((byte)1);writer.Write(reserve.Dungeon.Value);writer.Write((int)reserve.State);writer.Write(reserve.DelayRaw);
                    }
                    WriteSpan(writer,row.Action.Source);
                }
            }
            identity=Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
        }
        catch(EncoderFallbackException error){throw new InvalidDataException("Clock identities require well-formed UTF-16 and strict UTF-8.",error);}
        return new(program,sourceIdentity,identity,timestampFrequency,timerRows.ToImmutable(),deferredRows.ToImmutable());
    }
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool Span(StageSourceSpan? span,string path)=>span is not null&&span.ResourcePath==path
        &&span.StartLine>0&&span.EndLine>=span.StartLine&&Digest(span.NormalizedLfUtf8Sha256);
    private static bool Inside(StageSourceSpan? child,StageSourceSpan parent)=>Span(child,parent.ResourcePath)
        &&child!.StartLine>=parent.StartLine&&child.EndLine<=parent.EndLine;
    private static void WriteSpan(BinaryWriter writer,StageSourceSpan span)
    {writer.Write(span.ResourcePath);writer.Write(span.StartLine);writer.Write(span.EndLine);writer.Write(span.NormalizedLfUtf8Sha256);}
    private static InvalidDataException Invalid(string message)=>new(message);
}
