using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

// These are intact source items, not the equipment or lottery results of using
// them. AF044 kind11 uses039E8575 ->03B038E0; kind13 uses039E814C ->
// 04093680 ->03B038E0. Resource1738 is the crafting keep-socket flag.
// Kind12 (only effect) uses040A3710 ->03B038E0. Its extra fields9E0..9EF
// are assigned from the use call at040A3A3F, not from inventory item detail.
internal static class LocalPvfMonsterSourceAcquisition
{
    private static readonly HashSet<string> Common=new(StringComparer.Ordinal)
    {
        "name","explain","explain detail","flavor text","grade","rarity","usable job","/usable job",
        "attach type","minimum level","stack limit","weight","price","value","creation rate","icon","icon mark","field image",
        "move wav","stackable type","usable period","expiration date","daily delete item","weekly delete item",
        "fatiguetime monthly delete"
    };
    private static readonly string[] GroupFields=["emancipate group","input item","/input item","output item","/output item","/emancipate group"];
    internal static bool Matches(GiftResourceScript script)
    {
        string type=script.Section("stackable type");
        bool ticket=type=="`[etc]` 1"&&script.Fields.Any(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket");
        bool recipe=type=="`[etc]` 1"&&script.Fields.Any(f=>f.Name=="emancipate ticket");
        bool lottery=type=="`[upgradable legacy]` 1";
        bool effect=type=="`[only effect]` 0";
        if(!ticket&&!recipe&&!lottery&&!effect)return false;
        if((ticket?1:0)+(recipe?1:0)+(lottery?1:0)+(effect?1:0)!=1)
            throw new InvalidDataException("Monster source combines incompatible use families");
        var allowed=new HashSet<string>(Common,StringComparer.Ordinal);
        allowed.UnionWith(ticket?["equipment reinforcement ticket","equipment amplify reinforcement ticket","check usable itemlevel"]
            :recipe?["emancipate ticket","emancipate group","/emancipate group","input item","/input item","output item","/output item",
                "string data","/string data","need material","/need material","success rate","maintain ability","maintain socket stat"]
            :effect?["cool time","string data","/string data","shared effect"]
            :["int data","/int data","need material","/need material"]);
        if(script.Fields.Any(f=>!allowed.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()>1&&!(recipe&&GroupFields.Contains(g.Key))))
            throw new InvalidDataException("Monster source has unknown or duplicated acquisition metadata");
        if(ticket)
        {
            var rows=script.Fields.Where(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket").ToArray();
            var match=rows.Length==1?Regex.Match(rows[0].Value,@"^(\d+)\s+(\d+)\s+`fixed`\s+-1$",RegexOptions.CultureInvariant):Match.Empty;
            if(!match.Success||!uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint level)||level is 0 or >31
                ||!uint.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint rate)||rate>100)
                throw new InvalidDataException("Monster equipment-ticket use metadata is incomplete");
            string levels=script.Section("check usable itemlevel");
            if(levels.Length!=0){var range=Numbers(levels);if(range.Length!=2||range[0]>range[1])throw new InvalidDataException("Ticket use-level range is invalid");}
        }
        else if(recipe)
        {
            var kind=Numbers(script.Section("emancipate ticket"));var chance=Numbers(script.Section("success rate"));
            if(kind.Length!=1||kind[0]==0||chance.Length!=1||script.Section("maintain ability")!="`grade enchant`"
                ||script.Fields.Count(f=>f.Name=="maintain socket stat")!=1||script.Section("maintain socket stat").Length!=0)
                throw new InvalidDataException("Emancipate source requires its complete fixed resource metadata");
            string strings=Block(script,"string data",true);
            if(!Regex.IsMatch(strings,@"^(?:`[^`]*`\s*)+$",RegexOptions.CultureInvariant))throw new InvalidDataException("Recipe string data is malformed");
            var fields=script.Fields.ToArray();var groups=new HashSet<uint>();int count=0;
            for(int i=0;i<fields.Length;i++)
            {
                if(fields[i].Name!="emancipate group")continue;
                if(i+6>fields.Length||!fields.Skip(i).Take(6).Select(f=>f.Name).SequenceEqual(GroupFields)
                    ||fields[i+2].Value.Length!=0||fields[i+4].Value.Length!=0||fields[i+5].Value.Length!=0)
                    throw new InvalidDataException("Recipe group is not completely closed");
                var group=Numbers(fields[i].Value);var input=Numbers(fields[i+1].Value);var output=Numbers(fields[i+3].Value);
                if(group.Length!=1||!groups.Add(group[0])||input.Length%3!=0||output.Length%2!=0
                    ||Enumerable.Range(0,input.Length/3).Any(n=>input[n*3]==0||input[n*3+1]==0)
                    ||Enumerable.Range(0,input.Length/3).Select(n=>input[n*3+2]).Distinct().Count()!=input.Length/3
                    ||output.Any(n=>n==0))throw new InvalidDataException("Recipe input or output metadata is invalid");
                count++;
            }
            if(count==0||GroupFields.Any(name=>fields.Count(f=>f.Name==name)!=count))throw new InvalidDataException("Recipe group contains orphan fields");
        }
        else if(effect)
        {
            string strings=Block(script,"string data",true);var cooldown=Numbers(script.Section("cool time"));
            if(!Regex.IsMatch(strings,@"^`[^`]+`\s+`[^`]+`$",RegexOptions.CultureInvariant)
                ||cooldown.Length!=1||script.Section("shared effect") is not ("0" or "1"))
                throw new InvalidDataException("Visual-effect source requires its complete fixed resource metadata");
        }
        else
        {
            var rows=Numbers(Block(script,"int data",true));
            if(rows.Length%3!=0||Enumerable.Range(0,rows.Length/3).Any(n=>rows[n*3]==0||rows[n*3+2]==0)
                ||!Enumerable.Range(0,rows.Length/3).Any(n=>rows[n*3+1]>0))
                throw new InvalidDataException("Lottery source requires complete item weight quantity rows");
        }
        if(!ticket&&!effect)
        {
            string value=Block(script,"need material");
            if(value.Length!=0){var materials=Numbers(value);if(materials.Length%2!=0||materials.Any(n=>n==0))throw new InvalidDataException("Source material requirement is malformed");}
        }
        return true;
    }
    private static uint[] Numbers(string value)
    {
        var values=GiftResourceScript.Integers(value);
        if(values.Any(n=>n>int.MaxValue))throw new InvalidDataException("Source metadata exceeds native signed integers");
        return values;
    }
    private static string Block(GiftResourceScript script,string name,bool required=false)
    {
        var fields=script.Fields.ToArray();int index=Array.FindIndex(fields,f=>f.Name==name);
        if(index<0&&!required&&!fields.Any(f=>f.Name=="/"+name))return "";
        if(index<0||index+1>=fields.Length||fields[index].Value.Length==0||fields[index+1].Name!="/"+name||fields[index+1].Value.Length!=0)
            throw new InvalidDataException("Source block is incomplete: "+name);
        return fields[index].Value;
    }
}
