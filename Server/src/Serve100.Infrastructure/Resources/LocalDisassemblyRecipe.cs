using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Infrastructure.Resources;

internal sealed record LocalDisassemblyRecipe(uint BaseItem,uint BaseCount,LocalDisassemblyRecipe.OrdinaryPool? Ordinary=null)
{
    internal sealed record OrdinaryPool(ImmutableArray<uint> Additional,double LowDivisor,double HighDivisor,double LowChance,
        uint Expanded,double ExpandedDivisor,double ExtraChance,double ExpandedChance,int Level);
    internal IEnumerable<uint> OutputIds=>(Ordinary?.Additional??[]).Append(BaseItem).Append(Ordinary?.Expanded??0).Where(id=>id!=0);
    public static LocalDisassemblyRecipe Parse(uint template,string item,string config)
        =>Parse(template,item,new LocalDisassemblyConfiguration(config));
    public static LocalDisassemblyRecipe Parse(uint template,string item,LocalDisassemblyConfiguration config)
    {
        if(CommerceResourceTexts.Number(item,"disjoint",1)==0 || CommerceResourceTexts.Number(item,"cannot disjoint")!=0
            || CommerceResourceTexts.Block(item,"impossible contents").Contains("disjoint",StringComparison.OrdinalIgnoreCase)
            || CommerceResourceTexts.Section(item,"attach type").Contains("trade delete",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVF prohibits equipment disassembly");
        if(config.Event(template))throw new InvalidDataException("Event disassembly recipe is unsupported");
        if(config.Independent(template) is {} fixedOutput)return new(fixedOutput.Item,fixedOutput.Count);
        int rarity=checked((int)CommerceResourceTexts.Number(item,"rarity",-1)),level=Math.Max(1,checked((int)CommerceResourceTexts.Number(item,"minimum level",1)));
        double value=CommerceResourceTexts.ItemValue(item);
        var constants=config.Constants;
        if(rarity<0 || rarity+1>=constants.Length || constants.Any(x=>!double.IsFinite(x)) || constants[0]<=0 || constants[rarity+1]<0 || value<=0)
            throw new InvalidDataException("Disassembly base parameters are invalid");
        var cubeIds=config.Cubes;if(cubeIds.Length==0)throw new InvalidDataException("Disassembly cube mapping is absent");
        // Retained Serve100 DNF90 compatibility policy; native reader proves counts, not official server math.
        uint cubes=checked((uint)Math.Max(1,Math.Floor(value*constants[rarity+1]/constants[0])));
        var pools=Pools(config.Additional,4,rarity);
        var expanded=Pools(config.Expanded,3,rarity);
        if(expanded.Items.Length>1)throw new InvalidDataException("Multi-item expanded disassembly selection is unsupported");
        bool excluded=config.Excluded(template);
        return new(Id(cubeIds[0]),cubes,new(pools.Items,pools.Coefficients.ElementAtOrDefault(0),pools.Coefficients.ElementAtOrDefault(1),pools.Coefficients.ElementAtOrDefault(2),
            excluded?0:expanded.Items.FirstOrDefault(),expanded.Coefficients.ElementAtOrDefault(0),expanded.Coefficients.ElementAtOrDefault(1),expanded.Coefficients.ElementAtOrDefault(2),level));
    }
    private static (ImmutableArray<uint> Items,double[] Coefficients) Pools(LocalDisassemblyConfiguration.PoolInput input,int nonzeroWidth,int rarity)
    {
        var data=input.Data;var constants=input.Constants;
        ImmutableArray<uint> chosen=[];double[] coefficients=[];int at=0,cp=0,grade=0;
        while(at<data.Length)
        {
            double n=data[at++];if(n<0 || n!=Math.Truncate(n) || n>10000 || at+n>data.Length || cp>=constants.Length)throw new InvalidDataException("Disassembly output table truncated");
            int count=(int)n,width=constants[cp]==0?1:nonzeroWidth;if(cp+width>constants.Length)throw new InvalidDataException("Disassembly coefficient table truncated");
            if(grade++==rarity)
            {
                chosen=data.Skip(at).Take(count).Select(Id).ToImmutableArray();coefficients=constants.Skip(cp).Take(width).ToArray();
                if(count>0 && width==1)throw new InvalidDataException("Disassembly output lacks verified quantity coefficients");
                if(coefficients.Any(x=>!double.IsFinite(x) || x<0))throw new InvalidDataException("Disassembly coefficient invalid");
            }
            at+=count;cp+=width;
        }
        if(cp!=constants.Length)throw new InvalidDataException("Disassembly coefficient tail mismatch");return(chosen,coefficients);
    }
    private static uint Id(double value)=>value is >0 and <uint.MaxValue && value==Math.Truncate(value)?(uint)value:throw new InvalidDataException("Disassembly reward ID invalid");
    public IReadOnlyDictionary<uint,uint> Roll(Random? random)
    {
        var result=new Dictionary<uint,uint>{{BaseItem,BaseCount}};
        if(Ordinary is not {} pool)return result;
        int Next(int maximum)=>random?.Next(maximum)??RandomNumberGenerator.GetInt32(maximum);
        double Percent()=>Next(1_000_000)/10_000.0;
        uint Quantity(double divisor)
        {if(divisor<=0)return 1;double expected=pool.Level/divisor;return checked((uint)Math.Max(1,Math.Floor(expected)+(Percent()/100<expected-Math.Floor(expected)?1:0)));}
        void Add(uint id,uint count){if(count==0)throw new InvalidDataException("Disassembly amount is zero");result[id]=checked(result.GetValueOrDefault(id)+count);}
        if(!pool.Additional.IsEmpty){double divisor=Percent()<pool.LowChance && pool.LowDivisor>0?pool.LowDivisor:pool.HighDivisor;Add(pool.Additional[Next(pool.Additional.Length)],Quantity(divisor));}
        if(pool.Expanded!=0 && Percent()<pool.ExpandedChance)Add(pool.Expanded,checked(Quantity(pool.ExpandedDivisor)+(Percent()<pool.ExtraChance?1u:0u)));
        return result;
    }
}
