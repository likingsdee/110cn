using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

internal static class SirocoBossFormIdentity
{
    internal static string Hash(Action<BinaryWriter> append)
    {
        using var stream=new MemoryStream();
        using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),leaveOpen:true))append(writer);
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
    }
    internal static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    internal static void Evidence(BinaryWriter w,SirocoBossResourceEvidence e)
    {w.Write(e.Archive.Sha256);w.Write(e.Archive.Bytes);w.Write(e.ResourcePath);w.Write(e.EntrySha256);}
    internal static void Action(BinaryWriter w,StageAction action)
    {
        w.Write(action switch {StageSirocoSetBossType=>(byte)1,StageSirocoChangeBossType=>(byte)2,_=>throw new SirocoBossFormException("UnsupportedAction","Only frozen SET/CHANGE are supported.")});
        w.Write(action.Source.ResourcePath);w.Write(action.Source.StartLine);w.Write(action.Source.EndLine);w.Write(action.Source.NormalizedLfUtf8Sha256);
    }
}

/// <summary>Frozen externally verified typed metadata. No archive reader exists
/// here, and successful validation cannot authenticate its caller's evidence.</summary>
public sealed class SirocoBossFormSourceBindings
{
    private SirocoBossFormSourceBindings(LocalRaidMode mode,string source,string identity,SirocoBossResourceEvidence proc,
        StageSymbol origin,ImmutableArray<SirocoBossDungeonSourceBinding> slots,
        ImmutableArray<SirocoBossFormSourceBinding> forms,ImmutableArray<StageAction> actions)
    {Mode=mode;SourceIdentity=source;Identity=identity;ProcSource=proc;Origin=origin;Slots=slots;Forms=forms;Actions=actions;}
    public LocalRaidMode Mode {get;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    public StageSymbol Origin {get;}
    public SirocoBossResourceEvidence ProcSource {get;}
    public ImmutableArray<SirocoBossDungeonSourceBinding> Slots {get;}
    public ImmutableArray<SirocoBossFormSourceBinding> Forms {get;}
    public ImmutableArray<StageAction> Actions {get;}
    public static SirocoBossFormSourceBindings Freeze(StageProgram program,SirocoBossResourceEvidence proc,
        ImmutableArray<SirocoBossDungeonSourceBinding> slots,ImmutableArray<SirocoBossFormSourceBinding> forms)
    {
        SirocoBossFormException Invalid()=>new("InvalidSourceBinding","Complete same-archive ordinary source, canonical slots and real form entries are required.");
        int slotCount=program.Mode==LocalRaidMode.Guide?1:3;
        if(program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard)
            ||program.RaidType!=6||program.Common.PhaseMax!=2||program.Stages.IsDefault||program.Stages.Length!=2
            ||!program.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(new byte[]{0,1})
            ||program.Source.Archive is not {} archive||!SirocoBossFormIdentity.Digest(archive.Sha256)||archive.Bytes<=0
            ||string.IsNullOrWhiteSpace(program.Source.RulePath)||string.IsNullOrWhiteSpace(program.Source.SymbolPath)
            ||!SirocoBossFormIdentity.Digest(program.Source.RuleEntrySha256)||!SirocoBossFormIdentity.Digest(program.Source.RuleTextUtf8Sha256)
            ||!SirocoBossFormIdentity.Digest(program.Source.SymbolEntrySha256)||!SirocoBossFormIdentity.Digest(program.Source.SymbolTextUtf8Sha256)
            ||program.Stages.Any(s=>!SirocoBossFormIdentity.Digest(s.Source.NormalizedLfUtf8Sha256)))throw Invalid();
        bool Evidence(SirocoBossResourceEvidence? e,string suffix)=>e is not null&&e.Archive==archive
            &&!string.IsNullOrWhiteSpace(e.ResourcePath)&&e.ResourcePath.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)
            &&SirocoBossFormIdentity.Digest(e.EntrySha256);
        if(!Evidence(proc,".act")||slots.IsDefault||slots.Length!=slotCount||slots.Any(s=>s is null)
            ||forms.IsDefault||forms.Length!=3||forms.Any(f=>f is null)
            ||slots.Select(s=>s.Dungeon).Distinct().Count()!=slotCount||!forms.Select(f=>f.TypeValue).Order().SequenceEqual(new[]{0,1,2})
            ||forms.Any(f=>f.MonsterIndex<=0||f.PhaseShiftRaw.IsDefault||f.PhaseShiftRaw.Length!=2||!Evidence(f.MonsterSource,".mob"))
            ||forms.Select(f=>f.MonsterIndex).Distinct().Count()!=3
            ||forms.Select(f=>f.MonsterSource.ResourcePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=3)throw Invalid();
        var stage=program.Stages.Single(s=>s.WireIndex==1);
        if(stage.Dungeons.IsDefault||stage.Rules.IsDefault||stage.Rules.Any(r=>r.OrderedActions.IsDefault)||program.Special.SharedHp.IsDefault)throw Invalid();
        var ordered=slots.OrderBy(s=>s.TypeSymbol.Key).ToImmutableArray();
        for(int i=0;i<slotCount;i++)
        {
            var slot=ordered[i];string name=$"TRUECOFFIN{i+1} TYPE";
            if(slot.Dungeon.Value<=0||program.Mode==LocalRaidMode.Guide&&slot.Dungeon.Value!=100000411
                ||!stage.Dungeons.Any(d=>d.Id==slot.Dungeon)
                ||!program.Special.SharedHp.Any(b=>b.IncludedInOrdinaryScope&&b.Dungeon==slot.Dungeon)
                ||slot.TypeSymbol.Key!=221+i||slot.TypeSymbol.Name!=name
                ||!program.Symbols.TryGetValue(name,out var canonical)||canonical!=slot.TypeSymbol)throw Invalid();
        }
        if(!program.Symbols.TryGetValue("ORIGIN TYPE",out var origin)||origin.Key!=224||origin.Name!="ORIGIN TYPE"
            ||program.Symbols.Any(p=>p.Key!=p.Value.Name)||program.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=program.Symbols.Count)throw Invalid();
        var actions=stage.Rules.SelectMany(r=>r.OrderedActions).Where(a=>a is StageSirocoSetBossType or StageSirocoChangeBossType).ToImmutableArray();
        if(actions.IsEmpty||actions.Length>128||actions.Any(a=>a.Source.ResourcePath!=program.Source.RulePath
            ||a.Source.StartLine<=0||a.Source.EndLine<a.Source.StartLine||!SirocoBossFormIdentity.Digest(a.Source.NormalizedLfUtf8Sha256)))throw Invalid();
        string source=StageRuntimeKernel.SourceIdentity(program);var sorted=forms.OrderBy(f=>f.TypeValue).ToImmutableArray();
        string identity;
        try{identity=SirocoBossFormIdentity.Hash(w=>
        {
            w.Write("ordinary-siroco-form-source/v1");w.Write(source);SirocoBossFormIdentity.Evidence(w,proc);
            foreach(var slot in ordered){w.Write(slot.Dungeon.Value);w.Write(slot.TypeSymbol.Key);w.Write(slot.TypeSymbol.Name);}
            foreach(var form in sorted){w.Write(form.TypeValue);w.Write(form.MonsterIndex);w.Write(form.PhaseShiftRaw.Length);foreach(int raw in form.PhaseShiftRaw)w.Write(raw);SirocoBossFormIdentity.Evidence(w,form.MonsterSource);}
            w.Write(origin.Key);w.Write(origin.Name);w.Write(actions.Length);foreach(var action in actions)SirocoBossFormIdentity.Action(w,action);
        });}catch(EncoderFallbackException){throw Invalid();}
        return new(program.Mode,source,identity,proc,origin,ordered,sorted,actions);
    }
}
