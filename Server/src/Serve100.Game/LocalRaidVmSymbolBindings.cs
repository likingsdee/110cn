using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalRaidVmSymbolBinding(byte StageIndex,int RuleOrdinal,int ActionOrdinal,
    StageSetSymbol Action,string SourceKind,ImmutableArray<StageInitialHpSource> HpSources);

// Explicit local storage classification only. Input producers, actor HP and
// all dedicated domain effects retain their independent owner/consumer gates.
public sealed class LocalRaidVmSymbolBindings
{
    public const string PolicyIdentity="LocalExplicitVmLatchesCountersAndScriptHpProgressV1";
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    private static readonly ImmutableDictionary<(byte Raid,int Key),(string Name,string Kind)> Allowed=Rows().ToImmutableDictionary(r=>(r.Raid,r.Key),r=>(r.Name,r.Kind));
    private static IEnumerable<(byte Raid,int Key,string Name,string Kind)> Rows()
    {
        foreach(byte raid in new byte[]{3,6,7})
        {yield return(raid,105,"1PHASE SUCCESS","LifecycleLatch");yield return(raid,106,"2PHASE INIT","LifecycleLatch");yield return(raid,107,"1PHASE INIT","LifecycleLatch");}
        yield return(3,140,"PREPARE RAID","LifecycleLatch");
        foreach(var (key,name) in new (int,string)[]{(201,"FLOOR"),(243,"FLOOR FAIL"),(244,"GATE OF RULE ENTER"),(245,"ITEM DAMAGE COUNT")})yield return(6,key,name,"Counter");
        foreach(var (key,name) in new (int,string)[]{(201,"HARDMODE CLEAR COUNT"),(202,"SPECIAL DUNGEON STACK COUNT"),(229,"THRONECHAOS IN PARTY COUNT"),(245,"ITEM DAMAGE COUNT")})yield return(7,key,name,"Counter");
        foreach(var (key,name) in new (int,string)[]{(51,"100000596 DGN HP"),(52,"100000601 DGN HP"),(53,"100000603 DGN HP"),(55,"100000593 DGN HP"),(56,"100000594 DGN HP"),(57,"100000595 DGN HP"),(59,"100000598 DGN HP"),(60,"100000599 DGN HP"),(61,"100000600 DGN HP"),(63,"100000604 DGN HP"),(64,"100000605 DGN HP"),(65,"100000606 DGN HP")})yield return(7,key,name,"ScriptHpProgress");
    }
    private LocalRaidVmSymbolBindings(StageProgram program,string identity,ImmutableArray<LocalRaidVmSymbolBinding> entries)
    {Program=program;SourceIdentity=StageRuntimeKernel.SourceIdentity(program);Identity=identity;Entries=entries;}
    internal StageProgram Program {get;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public ImmutableArray<LocalRaidVmSymbolBinding> Entries {get;}
    private static InvalidDataException Invalid(string message)=>new(message);
    private static StageRuntimeException BadPlan(string message)=>new("InvalidDomainPlan",message);
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static void Text(string? value)
    {
        if(string.IsNullOrEmpty(value)||value.Length>4096||value.Contains('\0'))throw Invalid("Source classification text is missing or oversized.");
        try{_=StrictUtf8.GetByteCount(value);}catch(EncoderFallbackException error){throw new InvalidDataException("Classification identities require strict UTF8 text.",error);}
    }
    private static void Span(StageSourceSpan span,string path,StageSourceSpan? parent=null)
    {
        if(span is null||span.ResourcePath!=path||span.StartLine<=0||span.EndLine<span.StartLine||!Digest(span.NormalizedLfUtf8Sha256)
            ||parent is not null&&(span.StartLine<parent.StartLine||span.EndLine>parent.EndLine))throw Invalid("Source action/span does not belong to its exact rule/phase.");
    }
    private static void Canonical(StageProgram p,StageSymbol symbol)
    {Text(symbol.Name);if(symbol.Key<0||!p.Symbols.TryGetValue(symbol.Name,out var actual)||actual!=symbol)throw Invalid("Storage target/operand is not canonical in this source.");}
    private static bool Target(byte raid,StageSymbol symbol,out string kind)
    {
        if(Allowed.TryGetValue((raid,symbol.Key),out var row)&&row.Name==symbol.Name){kind=row.Kind;return true;}
        kind="";return false;
    }
    public static LocalRaidVmSymbolBindings Freeze(StageProgram p)
    {
        if(p is null||p.Source is null||p.Common is null||p.RaidType is not (0 or 1 or 2 or 3 or 6 or 7)||p.Symbols is null||p.Symbols.Count>4096
            ||p.Stages.IsDefaultOrEmpty||p.Stages.Length>2||p.Common.PhaseMax!=p.Stages.Length||p.Stages.Any(s=>s is null)
            ||!p.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(Enumerable.Range(0,p.Stages.Length).Select(n=>(byte)n)))
            throw Invalid("Complete ordinary source with bounded unique phase indices required.");
        var source=p.Source;
        if(source.Archive is not {} archive||archive.Bytes<=0||!Digest(archive.Sha256)||!Digest(source.RuleEntrySha256)||!Digest(source.RuleTextUtf8Sha256)
            ||!Digest(source.SymbolEntrySha256)||!Digest(source.SymbolTextUtf8Sha256))throw Invalid("Complete same-source rule/symbol/archive identity required.");
        Text(source.RulePath);Text(source.SymbolPath);
        if(p.Symbols.Any(pair=>pair.Key!=pair.Value.Name)||p.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=p.Symbols.Count)throw Invalid("Ambiguous canonical symbol table.");
        foreach(var symbol in p.Symbols.Values)Canonical(p,symbol);
        var builder=ImmutableArray.CreateBuilder<LocalRaidVmSymbolBinding>();int actions=0;
        foreach(var stage in p.Stages.OrderBy(s=>s.WireIndex))
        {
            Span(stage.Source,source.RulePath);
            if(stage.Rules.IsDefault||stage.Rules.Length>4096||stage.Dungeons.IsDefault||stage.Dungeons.Length>256)throw Invalid("Incomplete or unbounded phase arrays.");
            for(int ruleOrdinal=0;ruleOrdinal<stage.Rules.Length;ruleOrdinal++)
            {
                var rule=stage.Rules[ruleOrdinal];
                if(rule is null||rule.Ordinal!=ruleOrdinal||rule.OrderedActions.IsDefault||rule.OrderedActions.Length>8192)throw Invalid("Invalid ordered rule/action sequence.");
                for(int ordinal=0;ordinal<rule.OrderedActions.Length;ordinal++)
                {
                    if(++actions>16384)throw Invalid("Source action work exceeds the finite classification bound.");
                    if(rule.OrderedActions[ordinal] is not StageSetSymbol action||!Target(p.RaidType,action.Target,out string kind))continue;
                    Span(rule.Source,source.RulePath,stage.Source);Span(action.Source,source.RulePath,rule.Source);Canonical(p,action.Target);
                    if(!Enum.IsDefined(action.Operation)||action.Operand is not (StageConstantOperand or StageSymbolOperand)
                        ||action.Operation==StageSetOperation.AssignConstant&&action.Operand is not StageConstantOperand)
                        throw Invalid("Unsupported declared SET storage operation/operand.");
                    if(action.Operand is StageSymbolOperand operand)Canonical(p,operand.Symbol);
                    var hp=ImmutableArray<StageInitialHpSource>.Empty;
                    if(kind=="ScriptHpProgress")
                    {
                        var witnesses=ImmutableArray.CreateBuilder<StageInitialHpSource>();
                        foreach(var dungeon in stage.Dungeons.Where(d=>d is not null&&d.HpBinding is {} hpBind&&hpBind.Symbol==action.Target))
                        {
                            var dungeonHp=dungeon.HpBinding!;
                            if(dungeon.Id.Value<=0||dungeonHp.InitialValueRaw<0||!Enum.IsDefined(dungeon.InitialState))throw Invalid("Invalid HP INFO script-progress witness.");
                            Span(dungeon.Source,source.RulePath,stage.Source);
                            witnesses.Add(new(dungeon.Id,dungeonHp,dungeon.InitialState,dungeon.Source));
                        }
                        if(witnesses.Count==0||witnesses.Select(h=>h.Dungeon).Distinct().Count()!=witnesses.Count)throw Invalid("Storage HP classification requires actual unique same-phase HP INFO witnesses.");
                        hp=witnesses.OrderBy(h=>h.Dungeon.Value).ToImmutableArray();
                    }
                    builder.Add(new(stage.WireIndex,ruleOrdinal,ordinal,action,kind,hp));
                }
            }
        }
        var entries=builder.ToImmutable();
        string identity=Hash(w=>
        {
            w.Write(PolicyIdentity);w.Write(StageRuntimeKernel.SourceIdentity(p));w.Write(p.RaidType);
            w.Write(source.RulePath);w.Write(source.RuleEntrySha256);w.Write(source.RuleTextUtf8Sha256);w.Write(source.SymbolPath);w.Write(source.SymbolEntrySha256);w.Write(source.SymbolTextUtf8Sha256);w.Write(archive.Sha256);w.Write(archive.Bytes);
            foreach(var row in Allowed.OrderBy(r=>r.Key.Raid).ThenBy(r=>r.Key.Key)){w.Write(row.Key.Raid);w.Write(row.Key.Key);w.Write(row.Value.Name);w.Write(row.Value.Kind);}
            w.Write(p.Stages.Length);foreach(var stage in p.Stages.OrderBy(s=>s.WireIndex)){w.Write(stage.WireIndex);WriteSpan(w,stage.Source);}
            w.Write(entries.Length);foreach(var entry in entries)
            {
                w.Write(entry.StageIndex);w.Write(entry.RuleOrdinal);w.Write(entry.ActionOrdinal);w.Write(entry.SourceKind);
                WriteSpan(w,p.Stages.Single(s=>s.WireIndex==entry.StageIndex).Rules[entry.RuleOrdinal].Source);
                var a=entry.Action;WriteSymbol(w,a.Target);w.Write((int)a.Operation);
                if(a.Operand is StageConstantOperand value){w.Write((byte)1);w.Write(value.Value);}else{w.Write((byte)2);WriteSymbol(w,((StageSymbolOperand)a.Operand).Symbol);}
                WriteSpan(w,a.Source);w.Write(entry.HpSources.Length);foreach(var hp in entry.HpSources){w.Write(hp.Dungeon.Value);WriteSymbol(w,hp.HpBinding.Symbol);w.Write(hp.HpBinding.InitialValueRaw);w.Write((int)hp.InitialState);WriteSpan(w,hp.Source);}
            }
        });
        return new(p,identity,entries);
    }
    public bool CanPlan(StageAction action)=>action is StageSetSymbol set&&Entries.Any(e=>e.Action==set);
    public bool CanStore(byte phase,StageSymbol symbol)=>Entries.Any(e=>e.StageIndex==phase&&e.Action.Target==symbol);
    public StageStorageOnlySymbolRequest Plan(StageExecutionState current,StageDomainPlanningContext context,
        StageAction action,string domainIdentity,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(current is null||context is null||current.Scope is null||context.Scope!=current.Scope||current.Scope.SourceIdentity!=SourceIdentity
            ||current.Scope.RaidType!=Program.RaidType||current.Scope.Owner==Guid.Empty||current.Scope.RaidId==Guid.Empty||current.Scope.Epoch<=0||current.Scope.PhaseGeneration<=0
            ||current.Version<0||context.InputVersion!=current.Version||current.ClockTick<0||context.ClockTick<current.ClockTick
            ||context.Symbols is null||context.Symbols.Count>4096||context.PlannedDomainRequests is null||context.PlannedDomainRequests.Count>16384
            ||context.Symbols.Keys.Any(key=>!Program.Symbols.Values.Any(symbol=>symbol.Key==key))||!Digest(domainIdentity))
            throw BadPlan("Exact current owner/source/VM version, bounded prefix, clock and domain identity required.");
        if(action is not StageSetSymbol set||!Entries.Any(e=>e.StageIndex==current.Scope.StageIndex&&e.Action==set))throw BadPlan("Write is not a classified frozen declaration in this exact current phase.");
        if(context.SymbolDelta is not {} delta||delta.Symbol!=set.Target||delta.Before!=context.Symbols.GetValueOrDefault(set.Target.Key))
            throw BadPlan("An exact current canonical storage SymbolDelta is required.");
        try
        {
            int operand=set.Operand switch {StageConstantOperand value=>value.Value,StageSymbolOperand value=>context.Symbols.GetValueOrDefault(value.Symbol.Key),_=>throw BadPlan("Unknown storage operand.")};
            int expected=set.Operation switch {StageSetOperation.AssignConstant=>operand,StageSetOperation.Add=>checked(delta.Before+operand),StageSetOperation.Subtract=>checked(delta.Before-operand),_=>throw BadPlan("Unknown storage operation.")};
            if(delta.After!=expected)throw BadPlan("SymbolDelta After differs from checked frozen source arithmetic.");
            token.ThrowIfCancellationRequested();return new(set.Target,delta.Before,delta.After,domainIdentity);
        }
        catch(OverflowException error){throw new StageRuntimeException("InvalidDomainPlan","Checked storage arithmetic overflowed: "+error.GetType().Name);}
    }
    private static string Hash(Action<BinaryWriter> append)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,StrictUtf8,true))append(writer);
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
    }
    private static void WriteSymbol(BinaryWriter w,StageSymbol symbol){w.Write(symbol.Key);w.Write(symbol.Name);}
    private static void WriteSpan(BinaryWriter w,StageSourceSpan source){w.Write(source.ResourcePath);w.Write(source.StartLine);w.Write(source.EndLine);w.Write(source.NormalizedLfUtf8Sha256);}
}
