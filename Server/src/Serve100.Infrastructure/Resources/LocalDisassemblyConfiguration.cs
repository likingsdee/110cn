using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Infrastructure.Resources;

/// <summary>One immutable PVF configuration per commerce catalog, evaluated at the original validation points.</summary>
internal sealed class LocalDisassemblyConfiguration
{
    private readonly Lazy<ImmutableHashSet<double>> _events;
    private readonly Lazy<ImmutableArray<Lazy<IndependentGroup>>> _independent;
    private readonly Lazy<ImmutableHashSet<double>> _excluded;
    private readonly Lazy<ImmutableArray<double>> _constants;
    private readonly Lazy<ImmutableArray<double>> _cubes;
    private readonly Lazy<PoolInput> _additional;
    private readonly Lazy<PoolInput> _expanded;
    internal sealed record PoolInput(ImmutableArray<double> Data,ImmutableArray<double> Constants);
    private sealed record IndependentGroup(ImmutableHashSet<double> Inputs,Lazy<(uint Item,uint Count)> Output);

    public LocalDisassemblyConfiguration(string source)
    {
        _events=new(()=>
        {
            var values=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(source,"event result"));
            if(values.Length%3!=0)throw new InvalidDataException("Event disassembly recipe is unsupported");
            return Enumerable.Range(0,values.Length/3).Select(i=>values[i*3]).ToImmutableHashSet();
        });
        _independent=new(()=>CommerceResourceTexts.Blocks(CommerceResourceTexts.Block(source,"independent result"),"particular item")
            .Select(block=>new Lazy<IndependentGroup>(()=>new(
                CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(block,"input index")).ToImmutableHashSet(),
                new(()=>ReadIndependentOutput(block))))).ToImmutableArray());
        _excluded=new(()=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(source,"exclude additional result expand")).ToImmutableHashSet());
        _constants=new(()=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(source,"cube creation const")).ToImmutableArray());
        _cubes=new(()=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Blocks(source,"cube index")
            .SingleOrDefault(block=>block.Contains("[no element]",StringComparison.Ordinal))??"").ToImmutableArray());
        _additional=new(()=>ReadPool(source,"additional result","additional result const"));
        _expanded=new(()=>ReadPool(source,"additional result expand","additional result expand const"));
    }
    private static PoolInput ReadPool(string source,string name,string coefficientName)
        =>new(CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(source,name)).ToImmutableArray(),
            CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(source,coefficientName)).ToImmutableArray());
    public bool Event(uint template)=>_events.Value.Contains(template);
    internal static (uint Item,uint Count)? FixedOutput(string[] values)
    {
        static bool Integer(string field,out int value)=>int.TryParse(field,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value);
        if(values.Length==3 && Integer(values[0],out int item) && item>0 && Integer(values[1],out int weight) && weight==1000
            && Integer(values[2],out int count) && count>0)return ((uint)item,(uint)count);
        return null;
    }
    private static (uint Item,uint Count) ReadIndependentOutput(string block)
    {
        var fields=new GiftResourceScript(block).Fields;
        if(fields is [{Name:"input index"} inputs,{Name:"/input index",Value:""},
            {Name:"output index"} output,{Name:"/output index",Value:""}]
            && FixedOutput(output.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)) is {} reward
            && GiftResourceScript.Integers(inputs.Value).All(id=>id is >0 and <=int.MaxValue))
            return reward;
        throw new InvalidDataException("Independent disassembly recipe is unsupported");
    }
    public (uint Item,uint Count)? Independent(uint template)
    {
        (uint Item,uint Count)? fixedOutput=null;
        foreach(var block in _independent.Value)
        {
            var group=block.Value;
            if(!group.Inputs.Contains(template))continue;
            var output=group.Output.Value;
            if(fixedOutput is {} previous && previous!=output)throw new InvalidDataException("Conflicting independent disassembly recipes");
            fixedOutput=output;
        }
        return fixedOutput;
    }
    public bool Excluded(uint template)=>_excluded.Value.Contains(template);
    public ImmutableArray<double> Constants=>_constants.Value;
    public ImmutableArray<double> Cubes=>_cubes.Value;
    public PoolInput Additional=>_additional.Value;
    public PoolInput Expanded=>_expanded.Value;
}
