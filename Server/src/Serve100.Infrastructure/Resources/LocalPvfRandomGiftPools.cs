using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfRandomGiftPools
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];

    internal static bool IsRandomType(string type)=>type is "`[booster]` 0" or "`[booster]` 1" or "`[booster random]` 0";

    internal static ImmutableArray<LocalGiftBoxRandomPool> Parse(IReadOnlyList<GiftResourceScript.Field> fields,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial=null,bool isClient110=false)
    {
        var pools=ImmutableArray.CreateBuilder<LocalGiftBoxRandomPool>();int totalEntries=0;
        var tables=new Dictionary<(string,string),LocalGiftBoxRandomPool>();
        for(int at=0;at<fields.Count;at++)
        {
            var field=fields[at];
            if(field.Name.StartsWith('/'))
            {
                if(field.Value.Length!=0)throw new InvalidDataException("Random gift has content after a closing pool");
                continue;
            }
            if(pools.Count>=4096)throw new InvalidDataException("Random gift exceeds its pool budget");
            if(at+1>=fields.Count || fields[at+1].Name!="/"+field.Name)
                throw new InvalidDataException("Random gift pool is not closed: "+field.Name);
            // A repeated declaration is another independent draw from the same weighted rows.
            var key=(field.Name,field.Value);
            if(tables.TryGetValue(key,out var existing)){pools.Add(existing);continue;}
            string values=field.Value;ushort jobs=ushort.MaxValue;bool archerOnly=false;byte minimum=1,maximum=255;byte? grow=null;
            bool conditional=field.Name is "charactor" or "grow type";
            if(conditional)
            {
                var job=Regex.Match(values,@"^`\[([^\]]+)\]`\s+");
                if(!job.Success)throw new InvalidDataException("Random gift conditional job grammar is unsupported");
                string name=job.Groups[1].Value;int index=Array.IndexOf(Jobs,name);
                if(name=="all") jobs=ushort.MaxValue;
                else if(index>=0 && index<16) jobs=(ushort)(1<<index);
                else if(isClient110 && index==16) { jobs=0; archerOnly=true; }
                else throw new InvalidDataException("Random gift conditional job is unknown");
                values=values[job.Length..];
            }
            if(field.Name is "avatar" or "special avatar")
            {
                var avatar=ParseAvatars(values,resolve,resolveSpecial,ref totalEntries,isClient110);
                tables.Add(key,avatar);pools.Add(avatar);
                continue;
            }
            uint[] numbers=GiftResourceScript.Integers(values);
            bool equipRandomOption=isClient110 && field.Name=="equipment random option";
            int header=equipRandomOption?11:conditional?(field.Name=="grow type"?4:3):1;
            if(numbers.Length<header)throw new InvalidDataException("Random gift pool header is incomplete");
            if(conditional)
            {
                if(numbers[0] is 0 or >255 || numbers[1]<numbers[0] || numbers[1]>255)
                    throw new InvalidDataException("Random gift conditional level range is invalid");
                minimum=(byte)numbers[0];maximum=(byte)numbers[1];
                if(field.Name=="grow type")
                {
                    if(numbers[2]>255)throw new InvalidDataException("Random gift grow-type condition exceeds its native range");
                    grow=(byte)numbers[2];
                }
            }
            uint draws=numbers[header-1];
            if(draws is 0 or >255)throw new InvalidDataException("Random gift draw count is outside the supported range");
            int stride=field.Name=="broadcast"?4:3;
            bool triples=field.Name is "etc" or "equipment" or "stackable" or "creature" or "cera" or "emblem" or "booster" or "charactor" or "grow type"
                || equipRandomOption || (isClient110 && field.Name=="enchant card");
            if(!triples && field.Name!="broadcast")
                throw new InvalidDataException("Random gift pool requires an unsupported reward tuple: "+field.Name);
            if(numbers.Length==header || (numbers.Length-header)%stride!=0)
                throw new InvalidDataException("Random gift reward tuple width is invalid");
            LocalClient110OptionLevelRule? poolOptionRule=equipRandomOption && numbers[0]>0 && numbers[0]<=int.MaxValue && numbers[1]<=int.MaxValue && numbers[2]<=int.MaxValue
                ?new LocalClient110OptionLevelRule((int)numbers[0],(int)numbers[1],(int)numbers[2])
                :null;
            var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();ulong weight=0;
            for(int i=header;i<numbers.Length;i+=stride)
            {
                uint id=numbers[i],count=numbers[i+2];
                if(id==uint.MaxValue || count==0)throw new InvalidDataException("Random gift reward identity or quantity is invalid");
                if(++totalEntries>32768)throw new InvalidDataException("Random gift exceeds its reward budget");
                if(stride==4 && numbers[i+3]>1)throw new InvalidDataException("Random gift broadcast presentation flag is invalid");
                weight=checked(weight+numbers[i+1]);
                // Repeated IDs with different quantities/weights are distinct lottery outcomes.
                var reward=resolve(id,count,null);
                if(stride==4)reward=reward with {Broadcast=numbers[i+3]!=0};
                if(poolOptionRule is {} rule)reward=reward with {OptionLevelRule=rule};
                entries.Add(new(numbers[i+1],reward));
            }
            if(weight==0)throw new InvalidDataException("Random gift pool has no positive reward weight");
            var pool=new LocalGiftBoxRandomPool((int)draws,entries.ToImmutable())
                {UsableJobs=jobs,ArcherOnly=archerOnly,MinimumLevel=minimum,MaximumLevel=maximum,GrowType=grow};
            tables.Add(key,pool);pools.Add(pool);
        }
        if(pools.Count==0)throw new InvalidDataException("Random gift complete pool list is absent");
        if(pools.Sum(pool=>(long)pool.Entries.Length)>65536)throw new InvalidDataException("Random gift exceeds its expanded draw table budget");
        return pools.ToImmutable();
    }

    private static LocalGiftBoxRandomPool ParseAvatars(string value,Func<uint,uint,string?,LocalGiftBoxReward> resolve,
        Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial,ref int totalEntries,bool isClient110=false)
    {
        if(!Regex.IsMatch(value,@"^-?\d+(?:\s+-?\d+)*$"))throw new InvalidDataException("Random avatar integer grammar is unsupported");
        string[] cells=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        uint Unsigned(int at)=>uint.TryParse(cells[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint number)
            ?number:throw new InvalidDataException("Random avatar unsigned field is outside its native range");
        uint draws=Unsigned(0);
        if(draws is 0 or >255 || cells.Length==1 || (cells.Length-1)%5!=0)
            throw new InvalidDataException("Random avatar draw count or tuple width is invalid");
        var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();ulong totalWeight=0;
        for(int at=1;at<cells.Length;at+=5)
        {
            uint id=Unsigned(at),weight=Unsigned(at+1),count=Unsigned(at+2),ability=Unsigned(at+4);
            if(id is 0 or uint.MaxValue || count==0 || ability>byte.MaxValue
                || !long.TryParse(cells[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long period)
                || period is <int.MinValue or >int.MaxValue)
                throw new InvalidDataException("Random avatar identity, quantity, period or ability is invalid");
            if(isClient110 && period==-1)period=0;
            if(++totalEntries>32768)throw new InvalidDataException("Random gift exceeds its reward budget");
            totalWeight=checked(totalWeight+weight);
            LocalGiftBoxReward reward;
            if(period!=0)reward=resolve(id,count,"Random avatar relative period requires its verified native lifetime semantics");
            else if(resolveSpecial is null)reward=resolve(id,count,"Random avatar requires its complete special instance factory");
            else
            {
                // Local policy: only an explicitly permanent third model may be used for a zero-period random row.
                reward=resolveSpecial(id,count,3,0);
                if(reward.SpecialProduct is {} product && product.ResourcePeriod!=0)
                    reward=new(id,count,null,"Random avatar third creation model is not explicitly permanent");
            }
            reward=reward with {FixedAbility=(byte)ability};
            entries.Add(new(weight,reward));
        }
        if(totalWeight==0)throw new InvalidDataException("Random avatar pool has no positive reward weight");
        return new((int)draws,entries.ToImmutable());
    }
}
