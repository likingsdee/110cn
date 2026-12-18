using System.Collections.Immutable;
using System.Text;
namespace Serve100.Game;
public sealed record LocalRaidSirocoOccupancyPredicate(int RuleOrdinal,StageDungeonId Dungeon,StageSourceSpan RuleSource,StageSourceSpan EventSource,StageSourceSpan PredicateSource);
/// <summary>Only the selected Normal/Hard four Siroco phase0 zero-occupancy predicates.
/// Source proves their equality checks; native party/member cardinality is not known.</summary>
public sealed class LocalRaidSirocoOccupancyDefinition
{
    public const string Type="gate of rule";
    public const string Policy="LocalSingleAdmittedPartyEmptyOrOccupiedSirocoPhase0V1";
    private LocalRaidSirocoOccupancyDefinition(string identity,string source,
        ImmutableArray<LocalRaidSirocoOccupancyPredicate> predicates,ImmutableDictionary<StageDungeonId,string?> types)
    {Identity=identity;SourceIdentity=source;Predicates=predicates;Types=types;}
    public string Identity {get;}
    public string SourceIdentity {get;}
    public ImmutableArray<LocalRaidSirocoOccupancyPredicate> Predicates {get;}
    internal ImmutableDictionary<StageDungeonId,string?> Types {get;}
    internal static InvalidDataException Invalid(string message)=>new(message);
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static void Text(string? value)
    {
        if(string.IsNullOrEmpty(value)||value.Length>4096||value.Contains('\0'))throw Invalid("Invalid occupancy source text.");
        try{_=new UTF8Encoding(false,true).GetByteCount(value);}catch(EncoderFallbackException e){throw new InvalidDataException("Invalid occupancy UTF16 source text.",e);}
    }
    internal static void Span(StageSourceSpan span,string path,StageSourceSpan? parent=null)
    {
        if(span is null||span.ResourcePath!=path||span.StartLine<=0||span.EndLine<span.StartLine||!Hash(span.NormalizedLfUtf8Sha256)
            ||parent is not null&&(span.StartLine<parent.StartLine||span.EndLine>parent.EndLine))throw Invalid("Invalid occupancy source span.");
    }
    // Declaration detection is not coverage. Any declared predicate still has
    // to pass the complete strict Freeze and an original-context factory.
    public static bool Requires(StageProgram program)
    {
        if(program is null||program.Stages.IsDefault||program.Stages.Any(s=>s is null||s.Rules.IsDefault
            ||s.Rules.Any(r=>r is null||r.AllPredicates.IsDefault)))throw Invalid("Incomplete occupancy declaration arrays.");
        return program.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.AllPredicates).Any(p=>p is StageDungeonTypeInCountEquals);
    }
    public static LocalRaidSirocoOccupancyDefinition Freeze(StageProgram program,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(program is null||program.RaidType!=6||program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard)
            ||program.Common is not {PhaseMax:2}||program.Source is not {} source||source.Archive is not {} archive
            ||archive.Bytes<=0||!Hash(archive.Sha256)||!Hash(source.RuleEntrySha256)||!Hash(source.RuleTextUtf8Sha256)
            ||!Hash(source.SymbolEntrySha256)||!Hash(source.SymbolTextUtf8Sha256)||program.Stages.IsDefault
            ||program.Stages.Length!=2||program.Stages.Any(x=>x is null)||!program.Stages.Select(x=>x.WireIndex).Order().SequenceEqual(new byte[]{0,1}))
            throw Invalid("Occupancy requires complete Normal/Hard Siroco two-phase source identity.");
        int first=program.Mode==LocalRaidMode.Hard?100000343:100000231;
        Text(source.RulePath);Text(source.SymbolPath);var phase=program.Stages.Single(x=>x.WireIndex==0);
        Span(phase.Source,source.RulePath);
        if(phase.Dungeons.IsDefaultOrEmpty||phase.Dungeons.Length>256||phase.Dungeons.Any(x=>x is null)
            ||phase.Dungeons.Select(x=>x.Id).Distinct().Count()!=phase.Dungeons.Length)
            throw Invalid("Occupancy requires unique bounded current-phase declarations.");
        var types=ImmutableDictionary.CreateBuilder<StageDungeonId,string?>();
        foreach(var d in phase.Dungeons)
        {
            token.ThrowIfCancellationRequested();Span(d.Source,source.RulePath,phase.Source);
            if(d.Id.Value<=0||d.PartyMax<1)throw Invalid("Invalid occupancy dungeon declaration.");
            if(d.TypeRaw is not null)Text(d.TypeRaw);types.Add(d.Id,d.TypeRaw);
        }
        if(!phase.Dungeons.Where(x=>x.TypeRaw==Type).Select(x=>x.Id.Value).Order().SequenceEqual(Enumerable.Range(first,4)))
            throw Invalid("Gate-of-rule aliases differ from the selected mode's four dungeon declarations.");
        var rows=ImmutableArray.CreateBuilder<LocalRaidSirocoOccupancyPredicate>();
        foreach(var s in program.Stages)
        {
            token.ThrowIfCancellationRequested();Span(s.Source,source.RulePath);
            if(s.Rules.IsDefault||s.Rules.Any(x=>x is null)||s.Rules.Select(x=>x.Ordinal).Distinct().Count()!=s.Rules.Length)
                throw Invalid("Invalid occupancy rule declarations.");
            foreach(var r in s.Rules)
            {
                if(r.AllPredicates.IsDefault||r.AllPredicates.Any(x=>x is null))throw Invalid("Incomplete occupancy predicates.");
                var counts=r.AllPredicates.OfType<StageDungeonTypeInCountEquals>().ToArray();if(counts.Length==0)continue;
                if(s.WireIndex!=0||counts.Length!=1||counts[0].TypeRaw!=Type||counts[0].Count!=0
                    ||r.EventFilter is not StageDungeonEvent {Kind:StageDungeonEventKind.GaveUp} occurrence
                    ||occurrence.Dungeon.Value<first||occurrence.Dungeon.Value>=first+4||!types.TryGetValue(occurrence.Dungeon,out var raw)||raw!=Type)
                    throw Invalid("Only the selected mode's four phase0 gate-of-rule zero checks after real GaveUp are supported.");
                Span(r.Source,source.RulePath,s.Source);Span(occurrence.Source,source.RulePath,r.Source);Span(counts[0].Source,source.RulePath,r.Source);
                rows.Add(new(r.Ordinal,occurrence.Dungeon,r.Source,occurrence.Source,counts[0].Source));
            }
        }
        var ordered=rows.OrderBy(x=>x.Dungeon.Value).ToImmutableArray();
        if(ordered.Length!=4||!ordered.Select(x=>x.Dungeon.Value).SequenceEqual(Enumerable.Range(first,4)))
            throw Invalid("The complete four-predicate source contract is required.");
        string sourceIdentity=StageRuntimeKernel.SourceIdentity(program);
        string identity=OzmaSanityIdentity.Hash(w=>
        {
            void At(StageSourceSpan a){w.Write(a.ResourcePath);w.Write(a.StartLine);w.Write(a.EndLine);w.Write(a.NormalizedLfUtf8Sha256);}
            w.Write("local-siroco-occupancy-definition/v1");w.Write(Policy);w.Write(sourceIdentity);
            w.Write(source.RulePath);w.Write(source.RuleEntrySha256);w.Write(source.RuleTextUtf8Sha256);w.Write(source.SymbolPath);w.Write(source.SymbolEntrySha256);w.Write(source.SymbolTextUtf8Sha256);w.Write(archive.Sha256);w.Write(archive.Bytes);At(phase.Source);
            foreach(var d in phase.Dungeons.OrderBy(x=>x.Id.Value)){w.Write(d.Id.Value);w.Write(d.TypeRaw is not null);if(d.TypeRaw is not null)w.Write(d.TypeRaw);w.Write(d.PartyMax);At(d.Source);}
            foreach(var row in ordered){w.Write(row.RuleOrdinal);w.Write(row.Dungeon.Value);At(row.RuleSource);At(row.EventSource);At(row.PredicateSource);}
        });
        token.ThrowIfCancellationRequested();return new(identity,sourceIdentity,ordered,types.ToImmutable());
    }
}
