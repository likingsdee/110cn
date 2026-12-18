using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Preparation freezes only requested inventory identities; gameplay reads never open the archive.</summary>
public sealed partial class LocalCargoTransportCatalog:ILocalCargoTransportCatalog
{
    private const string ConfigPath="etc/cargotransportstone.etc";
    private readonly CommerceResourceTexts _resources;
    private readonly ILocalItemTemplates _templates;
    private readonly object _gate=new();
    private sealed record Snapshot(ImmutableDictionary<uint,LocalCargoTransportSource> Sources,
        ImmutableDictionary<uint,LocalCargoTransportEquipment> Equipment,
        ImmutableDictionary<int,LocalCargoTransportDefinition> Definitions,ImmutableHashSet<uint> Prepared,
        ImmutableDictionary<uint,string> Rejections)
    {public ImmutableDictionary<uint,LocalNpcCargoTransportQuote> NpcQuotes {get;init;}=ImmutableDictionary<uint,LocalNpcCargoTransportQuote>.Empty;}
    private Snapshot _snapshot=new(ImmutableDictionary<uint,LocalCargoTransportSource>.Empty,
        ImmutableDictionary<uint,LocalCargoTransportEquipment>.Empty,ImmutableDictionary<int,LocalCargoTransportDefinition>.Empty,
        ImmutableHashSet<uint>.Empty,ImmutableDictionary<uint,string>.Empty);
    private bool _configPrepared;
    public string? UnavailableReason {get;private set;}
    public IReadOnlyDictionary<uint,string> Rejections=>Volatile.Read(ref _snapshot).Rejections;
    public LocalCargoTransportCatalog(PvfResourceProvider resources,ILocalItemTemplates templates)
    {_resources=new(resources);_templates=templates;}
    private LocalCargoTransportCatalog(CommerceResourceTexts resources,ILocalItemTemplates templates)
    {_resources=resources;_templates=templates;}
    public static LocalCargoTransportCatalog Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ILocalItemTemplates templates,
        ResourceBudgetPolicy? budgetPolicy=null)
        =>new(new CommerceResourceTexts(texts,indices,budgetPolicy),templates);
    public LocalCargoTransportSource? Source(uint id)=>Volatile.Read(ref _snapshot).Sources.GetValueOrDefault(id);
    public LocalCargoTransportEquipment? Equipment(uint id)=>Volatile.Read(ref _snapshot).Equipment.GetValueOrDefault(id);
    public LocalCargoTransportDefinition? Definition(int type)=>Volatile.Read(ref _snapshot).Definitions.GetValueOrDefault(type);
    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_gate)
        {
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            var before=_snapshot;var definitions=before.Definitions;
            if(!_configPrepared)
            {
                try
                {
                    string config=_resources.Text(ConfigPath),hash=_resources.Hash(ConfigPath);
                    definitions=ReadDefinitions(config,hash,isClient110);
                    try{_npcQuoteRules=ReadNpcRules(config,hash,_resources.Text(NpcItemListPath),_resources.Hash(NpcItemListPath));}
                    catch(Exception ex) when(ResourceFailure(ex)){NpcQuoteUnavailableReason=ex.Message;}
                }
                catch(Exception ex) when(ResourceFailure(ex)){UnavailableReason=ex.Message;}
                _configPrepared=true;
            }
            var sources=before.Sources.ToBuilder();var equipment=before.Equipment.ToBuilder();
            var quotes=before.NpcQuotes.ToBuilder();
            var prepared=before.Prepared.ToBuilder();var rejected=before.Rejections.ToBuilder();
            foreach(uint id in ids.Distinct())
            {
                if(!prepared.Add(id))continue;
                try
                {
                    var template=_templates.Get(id);
                    string? path=_resources.TryResolve("equipment",id);bool gear=path is not null;
                    path??=_resources.TryResolve("stackable",id);
                    if(path is null){rejected[id]="Cargo transport resource index has no item identity";continue;}
                    string text=_resources.Text(path),hash=_resources.Hash(path);
                    if(template is not null&&(hash!=template.ResourceHash||gear!=(template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)))
                        throw new InvalidDataException("Cargo transport item resource identity changed");
                    if(gear)
                    {
                        var facts=ReadEquipment(id,text,hash,isClient110);equipment[id]=facts;
                        if(_npcQuoteRules is not null&&QuoteNpc(facts,_npcQuoteRules) is {} quote)quotes[id]=quote;
                    }
                    else if(ReadSource(id,text,hash,isClient110) is {} source)sources[id]=source;
                }
                catch(Exception ex) when(ResourceFailure(ex)){rejected[id]=ex.Message;}
            }
            Volatile.Write(ref _snapshot,new(sources.ToImmutable(),equipment.ToImmutable(),definitions,prepared.ToImmutable(),rejected.ToImmutable())
                {NpcQuotes=quotes.ToImmutable()});
            return sources.Count+equipment.Count;
        }
    }
    private static bool ResourceFailure(Exception ex)=>ex is InvalidDataException or IOException or KeyNotFoundException or OverflowException or FormatException;
    public static ImmutableDictionary<int,LocalCargoTransportDefinition> ReadDefinitions(string text,string hash,bool isClient110=false)
    {
        RequireHash(hash);var fields=new GiftResourceScript(text).Fields;
        var result=ImmutableDictionary.CreateBuilder<int,LocalCargoTransportDefinition>();var seen=new HashSet<int>();
        for(int at=0;at<fields.Count;at++)
        {
            if(fields[at].Name!="stone type")throw new InvalidDataException("Cargo transport configuration has a field outside a stone block");
            int end=at+1;while(end<fields.Count&&fields[end].Name is not ("/stone type" or "stone type"))end++;
            if(end>=fields.Count||fields[end].Name!="/stone type"||fields[end].Value.Length!=0)
                throw new InvalidDataException("Cargo transport stone block is not closed");
            if(!int.TryParse(fields[at].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int type))
                throw new InvalidDataException("Cargo transport stone type is malformed");
            if(!seen.Add(type)){result.Remove(type);at=end;continue;}
            try{result[type]=ReadDefinition(type,fields.Skip(at+1).Take(end-at-1).ToArray(),hash,isClient110);}
            catch(InvalidDataException){/* An unsupported stone does not authorize a wider fallback or suppress other types. */}
            at=end;
        }
        return result.ToImmutable();
    }
    private static readonly ImmutableHashSet<string> EquipmentTypes=ImmutableHashSet.Create(StringComparer.Ordinal,
        "weapon","coat","shoulder","pants","shoes","waist","amulet","wrist","ring","support","magic stone","earring","title name","creature");
    private static readonly ImmutableHashSet<string> DefinitionFields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "cargo transport stone grade","cargo transport stone rarity weight","cargo transport stone enable equip type",
        "cargo transport stone include index","cargo transport stone except index","force cargo transport stone include index",
        "cargo transport stone except etc","ui index","cargo transport stone soul index","cargo transport stone soul weight",
        "cargo transport stone chronicle cost","cargo transport stone element crystals cost weight",
        "cargo transport stone epic piece cost weight","cargo transport stone particular cost");
    private static readonly ImmutableHashSet<string> Client110ExtraDefinitionFields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "option level cost");
    private static LocalCargoTransportDefinition ReadDefinition(int type,IReadOnlyList<GiftResourceScript.Field> fields,string hash,bool isClient110=false)
    {
        if(fields.Any(f=>!DefinitionFields.Contains(f.Name.TrimStart('/'))&&!(isClient110&&Client110ExtraDefinitionFields.Contains(f.Name.TrimStart('/'))))
            ||fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Cargo transport definition has unknown or duplicate qualifications");
        string Value(string name)=>fields.FirstOrDefault(f=>f.Name==name)?.Value??"";
        foreach(var field in fields.Where(f=>f.Name.StartsWith('/')))
        {
            int close=Array.FindIndex(fields.ToArray(),f=>ReferenceEquals(f,field));
            if(field.Value.Length!=0||close==0||fields[close-1].Name!=field.Name[1..])
                throw new InvalidDataException("Cargo transport definition has a mismatched field close");
        }
        var grades=ImmutableArray.CreateBuilder<LocalCargoTransportGrade>();uint[] values=Numbers(Value("cargo transport stone grade"),true);
        if(values.Length%3!=0)throw new InvalidDataException("Cargo transport grades require complete minimum maximum count triples");
        for(int i=0;i<values.Length;i+=3)
        {
            if(values[i]==0||values[i]>values[i+1]||values[i+1]>byte.MaxValue||values[i+2]==0
                ||grades.Any(g=>values[i]<=g.Maximum&&values[i+1]>=g.Minimum))
                throw new InvalidDataException("Cargo transport grade ranges overlap or have invalid counts");
            grades.Add(new((byte)values[i],(byte)values[i+1],values[i+2]));
        }
        var rarities=ImmutableDictionary.CreateBuilder<byte,uint>();values=Numbers(Value("cargo transport stone rarity weight"),true);
        if(values.Length%2!=0)throw new InvalidDataException("Cargo transport rarity weights require pairs");
        for(int i=0;i<values.Length;i+=2)
        {
            if(values[i]>8||!rarities.TryAdd((byte)values[i],values[i+1]))throw new InvalidDataException("Cargo transport rarity is invalid or duplicated");
        }
        var types=Tags(Value("cargo transport stone enable equip type"),true).ToImmutableHashSet(StringComparer.Ordinal);
        if(types.Count==0||!types.IsSubsetOf(EquipmentTypes))throw new InvalidDataException("Cargo transport equipment classes are unsupported");
        ImmutableHashSet<uint> Ids(string name)
        {
            uint[] ids=Numbers(Value(name),true);
            if(ids.Any(id=>id is 0 or uint.MaxValue))throw new InvalidDataException("Cargo transport item identity is invalid");
            return ids.ToImmutableHashSet();
        }
        var exceptions=Tags(Value("cargo transport stone except etc"),false);
        if(exceptions.Any(tag=>tag is not ("growthType" or "periodEquipment")))throw new InvalidDataException("Cargo transport exception kind is unsupported");
        // These fields price the NPC operation. They must never become equipment levels or stone consumption tuples.
        foreach(var field in fields.Where(f=>f.Name is "cargo transport stone soul index" or "cargo transport stone soul weight"
            or "cargo transport stone chronicle cost" or "cargo transport stone element crystals cost weight"
            or "cargo transport stone epic piece cost weight" or "cargo transport stone particular cost" or "ui index"
            or "option level cost"))
            if(!Regex.IsMatch(field.Value,@"^-?\d+(?:\s+-?\d+)*$",RegexOptions.CultureInvariant))
                throw new InvalidDataException("Cargo transport NPC/display metadata is malformed");
        return new(type,hash,grades.ToImmutable(),rarities.ToImmutable(),types,Ids("cargo transport stone include index"),
            Ids("cargo transport stone except index"),Ids("force cargo transport stone include index"),
            exceptions.Contains("growthType"),exceptions.Contains("periodEquipment"));
    }
    private static readonly ImmutableHashSet<string> SourceFields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "name","explain","explain detail","flavor text","grade","rarity","usable job","attach type","minimum level",
        "weight","cool time","cooltime group","cooltime maintenance","icon","icon mark","icon marks","field image","stackable type",
        "item group name","move wav","string data","int data","expert type","stack limit","expiration date","usable period",
        "daily delete item","weekly delete item","price","value","action type","action usable place","Rarity possible explain",
        "total usable count","use action packet","item category",
        // Shop costs/counters are consumed when acquiring the stone, not when using it.
        // The extra explanation and animation fields only control presentation.
        "need material","purchase limit","daily purchase limit","explain alpha","additional effect ani");
    private static readonly ImmutableHashSet<string> Client110ExtraSourceFields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "impossible contents","fatiguetime monthly delete");
    public static LocalCargoTransportSource? ReadSource(uint id,string text,string hash,bool isClient110=false)
    {
        RequireHash(hash);var script=new GiftResourceScript(text);string action=script.Section("action type");
        if(!action.StartsWith("`[cargo transport stone]`",StringComparison.Ordinal))return null;
        var match=Regex.Match(action,@"^`\[cargo transport stone\]`\s+(\d+)$",RegexOptions.CultureInvariant);
        if(!match.Success||!int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int type)
            ||script.Fields.Any(f=>!SourceFields.Contains(f.Name.TrimStart('/'))
                &&!(isClient110&&Client110ExtraSourceFields.Contains(f.Name.TrimStart('/'))))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Cargo transport source has unknown action, restrictions or duplicate fields");
        foreach(var field in script.Fields.Where(f=>f.Name.StartsWith('/')))
        {
            var previous=script.Fields.LastOrDefault(f=>f.End==field.Start);
            if(field.Value.Length!=0||previous?.Name!=field.Name[1..])throw new InvalidDataException("Cargo source field close is mismatched");
        }
        if(isClient110&&script.Fields.FirstOrDefault(f=>f.Name=="impossible contents") is {} impossible)
        {
            var flags=Tags(impossible.Value,false);
            if(flags.Any(flag=>flag is not "gift"))
                throw new InvalidDataException("Cargo transport source has an unsupported impossible contents restriction");
        }
        if(script.Section("stackable type")!="`[etc]` 0")throw new InvalidDataException("Cargo transport source storage subtype is unsupported");
        var places=Tags(script.Section("action usable place"),true);
        if(places.Length==0||places.Any(place=>place is not ("village" or "seria room")))
            throw new InvalidDataException("Cargo transport source use scenes are unsupported");
        uint[] rarity=Numbers(script.Section("Rarity possible explain"),true);
        if(rarity.Length>9||rarity.Any(n=>n>1))throw new InvalidDataException("Cargo transport source rarity allowlist is malformed");
        uint Number(string name,uint defaultValue=0)
        {
            if(!script.Fields.Any(f=>f.Name==name))return defaultValue;
            uint[] numbers=Numbers(script.Section(name));return numbers.Length==1?numbers[0]:throw new InvalidDataException("Cargo source integer is not scalar");
        }
        uint cooldown=Number("cool time");if(cooldown>int.MaxValue)throw new InvalidDataException("Cargo source cooldown exceeds its supported range");
        if(script.Fields.Any(f=>f.Name=="cooltime maintenance")&&script.Section("cooltime maintenance")!="1 1 1")
            throw new InvalidDataException("Cargo source cooldown maintenance modes are unsupported");
        if(script.Fields.Any(f=>f.Name=="use action packet")&&Number("use action packet")>1)
            throw new InvalidDataException("Cargo source action packet flag is unsupported");
        int daily=-1;
        if(script.Fields.Any(f=>f.Name=="total usable count"))
        {
            if(!int.TryParse(script.Section("total usable count"),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out daily)||daily< -1)
                throw new InvalidDataException("Cargo source daily count is malformed");
        }
        var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.StackLimit==0)
            throw new InvalidDataException("Cargo source is not a supported intact ordinary stackable");
        return new(template,type,rarity.Select(n=>(byte)n).ToImmutableArray(),places.Contains("village"),places.Contains("seria room"))
            {CooldownMilliseconds=cooldown,CooldownGroup=script.Fields.Any(f=>f.Name=="cooltime group")?Number("cooltime group"):null,DailyLimit=daily};
    }
    public static LocalCargoTransportEquipment ReadEquipment(uint id,string text,string hash,bool isClient110=false)
    {
        RequireHash(hash);var script=new GiftResourceScript(text);
        var type=Regex.Match(script.Section("equipment type"),@"^`\[([^\]]+)\]`(?:\s+\d+)?$",RegexOptions.CultureInvariant);
        if(!type.Success||!EquipmentTypes.Contains(type.Groups[1].Value)||type.Groups[1].Value=="creature"
            ||!byte.TryParse(script.Section("rarity"),NumberStyles.None,CultureInfo.InvariantCulture,out byte rarity)||rarity>8
            ||!byte.TryParse(script.Section("minimum level"),NumberStyles.None,CultureInfo.InvariantCulture,out byte level)||level==0)
            throw new InvalidDataException("Cargo target equipment identity, rarity, level or type is unsupported");
        bool period=script.Fields.Any(f=>f.Name is "usable period" or "expiration date" or "period equipment");
        bool growth=script.Fields.Any(f=>f.Name is "growth type" or "equipment growth type");
        bool disabled=false;
        foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
        {
            if(field.Name=="impossible contents")
            {
                var flags=Tags(field.Value,false);
                disabled|=flags.Any(f=>f is "cargo transport" or "cargo transport stone" or "equipment transmission"
                    or "cargo transport stone unserviceability");
                if(flags.Any(f=>f.Contains("transport",StringComparison.OrdinalIgnoreCase)||f.Contains("transmission",StringComparison.OrdinalIgnoreCase))&&!disabled)
                    throw new InvalidDataException("Cargo target has an unrecognized transport restriction");
            }
            else if(Regex.IsMatch(field.Name,@"(?i)transport|transmission|transcend|cargo")
                ||Regex.IsMatch(field.Name,@"(?i)growth|period")
                    &&field.Name is not ("growth type" or "equipment growth type" or "usable period" or "period equipment")
                    &&!(isClient110&&field.Name is "new random option only growth" or "new random option exception growth"))
                throw new InvalidDataException("Cargo target has unrecognized eligibility metadata: "+field.Name);
        }
        return new(id,hash,type.Groups[1].Value,rarity,level,growth,period,disabled);
    }
    private static uint[] Numbers(string value,bool empty=false)=>GiftResourceScript.Integers(value,empty);
    private static ImmutableArray<string> Tags(string value,bool bracketed)
    {
        if(value.Length==0)return [];
        var matches=Regex.Matches(value,bracketed?@"\G\s*`\[([^\]]+)\]`\s*":@"\G\s*`([^`]+)`\s*",RegexOptions.CultureInvariant);
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=value.Length)throw new InvalidDataException("Cargo transport tag grammar is malformed");
        return matches.Select(m=>m.Groups[1].Value).ToImmutableArray();
    }
    private static void RequireHash(string hash)
    {if(hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new InvalidDataException("Cargo transport resource identity is missing");}
}
