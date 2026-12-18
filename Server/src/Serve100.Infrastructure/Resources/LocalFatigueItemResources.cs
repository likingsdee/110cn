using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Ordinary finite sources with one native add-fatigue action and optional per-template daily limit.</summary>
public sealed class LocalFatigueItemResources : ILocalFatigueItemCatalog
{
    private ImmutableDictionary<uint,LocalFatigueItemDefinition> _definitions=ImmutableDictionary<uint,LocalFatigueItemDefinition>.Empty;
    private static readonly HashSet<string> Allowed=new(StringComparer.Ordinal)
    {
        "name","name2","explain","basic explain","flavor text","grade","rarity","usable job","attach type","minimum level",
        "maximum level","icon","icon mark","field image","weight","price","value","stackable type","item group name","move wav",
        "use wav","stack limit","item category","impossible contents","expiration date","usable period","daily delete item",
        "weekly delete item","cool time","cooltime group","cooltime maintenance","action usable place","use action packet","action type",
        "need material","purchase limit","daily purchase limit","reset daily purchase item","total usable count","fatiguetime monthly delete"
    };
    public LocalFatigueItemDefinition? GetFatigueItem(uint template)=>_definitions.GetValueOrDefault(template);
    public bool Prepare(LocalItemTemplate template,string text,bool isClient110=false)
    {
        if(!text.Contains("[add fatigue]",StringComparison.Ordinal))return false;
        LocalFatigueItemDefinition parsed;
        try{parsed=Parse(template,text,isClient110);}catch(InvalidDataException){return false;}
        _definitions=_definitions.SetItem(template.TemplateId,parsed);return true;
    }
    public static LocalFatigueItemDefinition Parse(LocalItemTemplate template,string text,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        string[] blocks=isClient110
            ?["action type","usable job","item category","impossible contents","action usable place","need material","purchase limit","icon marks"]
            :["action type","usable job","item category","impossible contents","action usable place","need material","purchase limit"];
        foreach(var field in script.Fields)
        {
            string bare=field.Name.TrimStart('/');
            bool allowed=Allowed.Contains(bare)||isClient110&&bare is "icon marks" or "expert type" or "hide booster info" or "mileage item version";
            if(!allowed||field.Name.StartsWith('/')&&!blocks.Contains(field.Name[1..]))
                throw new InvalidDataException("Fatigue item has unsupported effects, usage counts or qualifications: "+field.Name);
        }
        foreach(string field in script.Fields.Where(f=>!f.Name.StartsWith('/')).Select(f=>f.Name).Distinct())
            _=script.Section(field);
        foreach(string field in blocks)
        {
            int opens=script.Fields.Count(f=>f.Name==field),closes=script.Fields.Count(f=>f.Name=="/"+field);
            if(opens!=closes||opens>1||script.Section("/"+field).Length!=0)
                throw new InvalidDataException("Fatigue item block is incomplete or repeated: "+field);
        }
        if(!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65
            ||template.LastBagSlot!=120||script.Section("stackable type")!="`[expert town potion]` 0"
            ||script.Section("item group name") is not ("" or "`potion`"))
            throw new InvalidDataException("Fatigue item requires the verified finite expert-town potion core");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Fatigue item differs from its complete acquisition template");
        var match=Regex.Match(script.Section("action type"),@"^`\[add fatigue\]`\s+(\d+)$");
        if(!match.Success||!ushort.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort amount)
            ||amount is 0 or >LocalFatigueItemRules.NativeMaximum)
            throw new InvalidDataException("Fatigue item requires one verified positive recovery parameter no greater than 156");
        uint Number(string name,uint fallback,uint maximum=uint.MaxValue)
        {
            if(!script.Fields.Any(f=>f.Name==name))return fallback;
            return uint.TryParse(script.Section(name),NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
                ?n:throw new InvalidDataException("Invalid fatigue item scalar: "+name);
        }
        uint maxLevelCap=isClient110?110u:100u;
        uint minimum=Number("minimum level",1,maxLevelCap),maximum=Number("maximum level",maxLevelCap,maxLevelCap);
        if(minimum==0||minimum!=template.MinimumLevel||maximum<minimum||Number("use action packet",0,1)!=1)
            throw new InvalidDataException("Fatigue item level or native action packet qualification is inconsistent");
        // The three native booleans are retained in the item cooldown entry.
        // Support the reviewed preserve-all shape; other maintenance modes need their own lifecycle owner.
        if(script.Fields.Any(f=>f.Name=="cooltime maintenance")&&script.Section("cooltime maintenance")!="1 1 1")
            throw new InvalidDataException("Fatigue item cooldown maintenance mode is not verified");
        var places=Tags(script.Section("action usable place"),true);
        if(places.IsEmpty||places.Any(p=>p is not ("village" or "seria room" or "dont use assult")&&!(isClient110&&p=="dungeon")))
            throw new InvalidDataException("Fatigue item requires a verified village or Seria-room restriction");
        // These definitions are accepted only in the ordinary town owner, so
        // the separate assault/dungeon scenes remain outside the town executor.
        places=places.Where(p=>p is not ("dont use assult" or "dungeon")).ToImmutableArray();
        if(isClient110&&places.Contains("village")&&!places.Contains("seria room"))
            places=places.Add("seria room");
        if(places.IsEmpty)throw new InvalidDataException("Fatigue item has no supported usable place");
        if(Tags(script.Section("item category"),false).Any(p=>p!="event"))
            throw new InvalidDataException("Fatigue item has an unsupported category, including PC-bang qualification");
        var contents=Tags(script.Section("impossible contents"),false);
        if(contents.Any(p=>p is not ("gift" or "ban redeemitem" or "charac cargo" or "hardcore mode" or "delete booster")))
            throw new InvalidDataException("Fatigue item has an unsupported content restriction");
        // Purchase metadata does not charge a second cost or create a daily-use limit.
        if(script.Fields.Any(f=>f.Name=="need material"))
        {
            uint[] cost=GiftResourceScript.Integers(script.Section("need material"));
            if(cost.Length==0||cost.Length%2!=0||cost.Any(n=>n is 0 or >int.MaxValue))
                throw new InvalidDataException("Fatigue item purchase material metadata is malformed");
        }
        if(script.Fields.Any(f=>f.Name=="purchase limit")&&!Regex.IsMatch(script.Section("purchase limit"),@"^`(?:account` `(?:weekly|accumulate)|character` `weekly)` [1-9]\d*$"))
            throw new InvalidDataException("Fatigue item purchase limit metadata is unsupported");
        // The native 490002849 definition spells this acquisition-only scope
        // 'chraracter'. It still does not impose a fatigue-use count or extra fee.
        if(script.Fields.Any(f=>f.Name=="daily purchase limit")&&!Regex.IsMatch(script.Section("daily purchase limit"),@"^`(?:account|chraracter)` [1-9]\d*$"))
            throw new InvalidDataException("Fatigue item daily purchase metadata is unsupported");
        if(script.Fields.Any(f=>f.Name=="reset daily purchase item")&&script.Section("reset daily purchase item").Length!=0)
            throw new InvalidDataException("Fatigue item daily purchase reset metadata is malformed");
        uint daily=Number("total usable count",0,byte.MaxValue);
        if(script.Fields.Any(f=>f.Name=="total usable count")&&daily==0)
            throw new InvalidDataException("Fatigue item daily use limit must be positive");
        return new(template,amount,(byte)maximum,Number("cool time",0,int.MaxValue),
            script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group",0):null,places)
            {DailyLimit=(byte)daily,ConsumeSource=!contents.Contains("delete booster")};
    }
    private static ImmutableArray<string> Tags(string text,bool bracketed)
    {
        if(text.Length==0)return [];
        var matches=Regex.Matches(text,bracketed?@"\G\s*`\[([^\]]+)\]`\s*":@"\G\s*`([^`]+)`\s*");
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length)
            throw new InvalidDataException("Fatigue item tag list is malformed");
        var values=matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
        if(values.Distinct().Count()!=values.Length)throw new InvalidDataException("Fatigue item repeats a restriction");
        return values;
    }
}
