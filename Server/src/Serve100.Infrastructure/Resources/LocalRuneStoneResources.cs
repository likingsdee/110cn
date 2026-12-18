using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen native rune resources; effects remain resource facts and never become mutable instance options.</summary>
public static class LocalRuneStoneResources
{
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    private static readonly string[] Camps=["terracotta","circlemage","guardians","antiquitylibrary","secondpact"];
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {
        "name","explain","explain detail","flavor text","grade","rarity","usable job","/usable job","attach type",
        "minimum level","icon","icon mark","field image","stackable type","move wav","weight","price","value","creation rate",
        "usable first growtype","/usable first growtype","rune skillIndex","rune option","equipment parameter","/equipment parameter",
        "skill data up","/skill data up"
    };
    public static LocalGiftSpecialProduct ParseProduct(uint id,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        if(script.Fields.FirstOrDefault(field=>!Fields.Contains(field.Name)) is {} unknown)
            throw new InvalidDataException("Rune stone requires unsupported instance or resource metadata: "+unknown.Name);
        foreach(var duplicate in script.Fields.GroupBy(field=>field.Name,StringComparer.Ordinal))
            if(duplicate.Count()>1&&duplicate.Key is not ("skill data up" or "/skill data up"))
                throw new InvalidDataException("Rune stone has duplicated resource metadata: "+duplicate.Key);
        var scopes=new Stack<string>();int effects=0;
        foreach(var field in script.Fields)
        {
            if(field.Name.StartsWith('/'))
            {
                if(scopes.Count==0||scopes.Pop()!=field.Name[1..]||field.Value.Length!=0)
                    throw new InvalidDataException("Rune stone resource block is unbalanced");
                continue;
            }
            if(field.Name=="skill data up")
            {
                if(scopes.Count!=1||scopes.Peek()!="equipment parameter")
                    throw new InvalidDataException("Rune stone skill effects must belong to its equipment parameter resource");
                ValidateEffects(field.Value);effects++;scopes.Push(field.Name);continue;
            }
            if(scopes.Count!=0)throw new InvalidDataException("Rune stone has misplaced resource metadata");
            if(field.Name is "usable job" or "usable first growtype" or "equipment parameter")
            {
                if(field.Name=="equipment parameter"&&field.Value.Length!=0)
                    throw new InvalidDataException("Rune stone equipment parameter has unsupported inline data");
                scopes.Push(field.Name);
            }
        }
        if(scopes.Count!=0||effects==0||!script.Fields.Any(field=>field.Name=="equipment parameter"))
            throw new InvalidDataException("Rune stone resource blocks or skill effects are incomplete");
        if(script.Section("stackable type")!="`[rune]` 0"||script.Section("attach type")!="`[trade]`")
            throw new InvalidDataException("Rune stone requires native rune subtype0 and permanent trade state");
        var job=Regex.Match(script.Section("usable job"),@"^`\[([^\]]+)\]`$",RegexOptions.CultureInvariant);
        int jobIndex=job.Success?Array.IndexOf(Jobs,job.Groups[1].Value):-1;
        uint[] grows=GiftResourceScript.Integers(script.Section("usable first growtype"));
        uint rarity=Unsigned(script.Section("rarity")),skill=Unsigned(script.Section("rune skillIndex"));
        uint minimum=Unsigned(script.Section("minimum level"));
        var option=Regex.Match(script.Section("rune option"),@"^`([^`]+)`\s+(\d+)$",RegexOptions.CultureInvariant);
        int camp=option.Success?Array.IndexOf(Camps,option.Groups[1].Value):-1;
        if(jobIndex<0||grows.Length>6||grows.Any(g=>g>5)||grows.Distinct().Count()!=grows.Length
            ||(jobIndex is 9 or 10?grows.Length!=1||grows[0]!=0:grows.Contains(0u))
            ||rarity>3||skill is 0 or >ushort.MaxValue||minimum!=(rarity==3?100u:95u)
            ||camp<0||Unsigned(option.Groups[2].Value)!=rarity)
            throw new InvalidDataException("Rune stone profession, rarity, camp, skill or level is invalid");
        foreach(string field in new[]{"price","value","weight","creation rate"})
            if(script.Section(field) is {Length:>0} value&&Unsigned(value)!=0)
                throw new InvalidDataException("Rune stone acquisition baseline is unsupported: "+field);
        if(script.Section("grade") is {Length:>0} grade)_=Unsigned(grade);
        ushort growTypes=checked((ushort)grows.Aggregate(0u,(mask,grow)=>mask|(1u<<(int)grow)));
        var facts=new LocalRuneStoneTemplate((byte)jobIndex,growTypes,(byte)rarity,(byte)(camp+1),skill);
        ushort usableJobs=jobIndex<16?(ushort)(1<<jobIndex):ushort.MaxValue;
        var template=new LocalSpecialTemplate(id,LocalSpecialItemKind.RuneStone,320,0,(byte)minimum,usableJobs,hash){RuneStone=facts};
        if(!LocalSpecialAssetsRules.ValidTemplate(template))throw new InvalidDataException("Rune stone complete special template is invalid");
        return new(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
    }
    private static void ValidateEffects(string value)
    {
        // Native runes use attack/cooldown effects and static/level skill-table
        // entries, sometimes targeting related skills. Preserve the complete
        // source hash rather than reducing these effects to instance fields.
        var rows=Regex.Matches(value,@"\G\s*`\[([^\]]+)\]`\s+(\d+)\s+`\[all\]`\s+`\[(skill attack data|cooltime|static|level)\]`\s+(\d+)\s+`(%|\+)`\s+(-?\d+(?:\.\d+)?)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count==0||!string.IsNullOrWhiteSpace(value[consumed..]))throw new InvalidDataException("Rune stone skill effect grammar is unsupported");
        foreach(Match row in rows)
        {
            if(Array.IndexOf(Jobs,row.Groups[1].Value)<0||Unsigned(row.Groups[2].Value) is 0 or >ushort.MaxValue
                ||!float.TryParse(row.Groups[6].Value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out float amount)
                ||!float.IsFinite(amount))
                throw new InvalidDataException("Rune stone skill effect parameters are invalid");
            _=Unsigned(row.Groups[4].Value);
        }
    }
    private static uint Unsigned(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)&&number<=int.MaxValue
        ?number:throw new InvalidDataException("Rune stone resource integer is outside its native signed-I32 range");
}
