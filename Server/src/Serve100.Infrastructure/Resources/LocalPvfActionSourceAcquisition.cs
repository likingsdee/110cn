using System.Globalization;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Intact action sources; acquisition does not execute their later target or slot action.</summary>
internal static class LocalPvfActionSourceAcquisition
{
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {
        "name","explain","explain detail","flavor text","grade","rarity","usable job","/usable job",
        "attach type","minimum level","stack limit","usable period","expiration date","daily delete item","weekly delete item","fatiguetime monthly delete",
        "icon","icon mark","icon marks","/icon marks","field image","move wav","stackable type","action type","/action type","use action packet",
        "action type etc reference","/action type etc reference","type","group","/group",
        "action usable place","/action usable place","need material","/need material","daily purchase limit","purchase limit","/purchase limit",
        "string data","/string data","int data","/int data","stackable action limit indexes","/stackable action limit indexes","cool time","cooltime group",
        "item category","/item category","price","value"
    };

    internal static int? TryReadChangeAvatarReferenceGroup(GiftResourceScript script)
    {
        var fields=script.Fields.ToArray();
        bool hasAny=fields.Any(f=>f.Name is "action type etc reference" or "/action type etc reference" or "type" or "group");
        if(!hasAny)return null;
        var starts=fields.Where(f=>f.Name=="action type etc reference").ToArray();
        var ends=fields.Where(f=>f.Name=="/action type etc reference").ToArray();
        var types=fields.Where(f=>f.Name=="type").ToArray();
        var groups=fields.Where(f=>f.Name=="group").ToArray();
        if(starts.Length!=1||ends.Length!=1||types.Length!=1||groups.Length!=1
            ||starts[0].Value.Length!=0||ends[0].Value.Length!=0
            ||types[0].Value!="`[change avatar]`"
            ||!int.TryParse(groups[0].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int groupIndex)||groupIndex<=0)
            throw new InvalidDataException("Action source etc reference block is invalid");
        int sIdx=Array.IndexOf(fields,starts[0]),tIdx=Array.IndexOf(fields,types[0]),gIdx=Array.IndexOf(fields,groups[0]),eIdx=Array.IndexOf(fields,ends[0]);
        bool validLayout=tIdx==sIdx+1&&gIdx==sIdx+2
            &&(eIdx==sIdx+3||(eIdx==sIdx+4&&fields[sIdx+3].Name=="/group"&&fields[sIdx+3].Value.Length==0));
        if(!validLayout)
            throw new InvalidDataException("Action source etc reference block layout is invalid");
        return groupIndex;
    }

    internal static bool RequireMetadata(GiftResourceScript script,uint id=0,bool isClient110=false)
    {
        if(script.Fields.Any(field=>field.Name=="action type"&&field.Value.StartsWith("`[equipment item period change]`",StringComparison.Ordinal)))
            return RequireEquipmentPeriodChange(script,isClient110);
        if(script.Fields.Any(field=>field.Name=="action type"&&field.Value.StartsWith("`[add skin storage]`",StringComparison.Ordinal)))
            return id is 490018228 or 490020090 or 490021214?RequireRaidSkinStorage(id,script):RequireSkinStorage(script);
        if(script.Fields.Any(field=>field.Name=="action type"&&field.Value.StartsWith("`[change bg select character]`",StringComparison.Ordinal)))
            return isClient110?RequireClient110Background(script):RequireFestivalExchangeAction(script,true);
        if(script.Fields.Any(field=>field.Name=="action type"&&field.Value.StartsWith("`[emblem move]`",StringComparison.Ordinal)))
            return RequireFestivalExchangeAction(script,false);
        // Other existing source families keep their own acquisition contracts.
        bool candidate=script.Fields.Any(field=>field.Name=="action type"
            &&Regex.IsMatch(field.Value,@"^`\[(?:open creature skin slot|change avatar)\]`(?:\s|$)",RegexOptions.CultureInvariant));
        if(!candidate)return false;
        if(script.Fields.FirstOrDefault(field=>!Fields.Contains(field.Name)) is {} unsupported)
            throw new InvalidDataException("Action source has unsupported acquisition metadata: "+unsupported.Name);
        if(script.Fields.GroupBy(field=>field.Name,StringComparer.Ordinal).Any(group=>group.Key!="int data"&&group.Count()!=1))
            throw new InvalidDataException("Action source has duplicated metadata");
        if(script.Fields.Any(field=>field.Name=="icon marks")!=script.Fields.Any(end=>end.Name=="/icon marks"&&end.Value.Length==0))
            throw new InvalidDataException("Action source block is absent, duplicated or incomplete: icon marks");
        if(script.Fields.Any(field=>field.Name=="fatiguetime monthly delete"&&field.Value.Length!=0))
            throw new InvalidDataException("Monthly deletion requires the exact empty stackable marker");
        foreach(string field in new[]{"price","value"})
            if(script.Fields.Any(f=>f.Name==field)
                &&!uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Action source monetary metadata must be an unsigned integer: "+field);
        string action=Block(script,"action type",true);
        bool skin=action=="`[open creature skin slot]`";
        int? referenceGroup=TryReadChangeAvatarReferenceGroup(script);
        var conversion=Regex.Match(action,@"^`\[change avatar\]`\s+(.+)$",RegexOptions.CultureInvariant|RegexOptions.Singleline);
        bool refConversion=!skin&&action=="`[change avatar]`"&&referenceGroup is >0;
        if(skin&&referenceGroup is not null)throw new InvalidDataException("Pet skin-slot source cannot declare etc reference");
        if(!skin&&conversion.Success&&referenceGroup is not null)throw new InvalidDataException("Avatar conversion source cannot mix inline rows and etc reference");
        if(!skin&&!conversion.Success&&!refConversion)throw new InvalidDataException("Action source parameters are incomplete");
        string category=Block(script,"item category");
        if(category.Length!=0&&(!skin||category!="`event`"))
            throw new InvalidDataException("Action source item category is outside the verified event-ticket metadata");
        if(script.Section("stackable type")!=(skin?"`[etc]` 1":"`[etc]` 0"))
            throw new InvalidDataException("Action source requires its complete native stackable type");

        if(skin)
        {
            if(script.Fields.Any(field=>field.Name is "stackable action limit indexes" or "/stackable action limit indexes" or "int data" or "/int data" or "string data" or "/string data"))
                throw new InvalidDataException("Pet skin-slot source has unsupported additional action data");
        }
        else
        {
            if(refConversion)
            {
                if(script.Fields.Any(field=>field.Name is "stackable action limit indexes" or "/stackable action limit indexes"))
                    throw new InvalidDataException("Referenced avatar conversion source cannot declare inline action limit indexes");
            }
            else
            {
                // 052F211B reads the action and consecutive signed I32 parameters into resource7F0.
                // This acquisition class covers the complete fixed conversion rows observed here.
                int[] values=SignedList(conversion.Groups[1].Value);
                if(values.Length%4!=0||Enumerable.Range(0,values.Length/4).Any(index=>values[index*4]<=0||values[index*4+1]<=0
                    ||values[index*4+2]!=0||values[index*4+3]!=5)
                    ||Enumerable.Range(0,values.Length/4).Select(index=>values[index*4]).Distinct().Count()!=values.Length/4)
                    throw new InvalidDataException("Avatar conversion source requires unique complete native conversion rows");
                string limits=Block(script,"stackable action limit indexes");
                if(limits.Length!=0)
                {
                    int[] indexes=SignedList(limits);
                    if(indexes.Any(value=>value<=0)||indexes.Distinct().Count()!=indexes.Length
                        ||!Enumerable.Range(0,values.Length/4).Select(index=>values[index*4]).ToHashSet().IsSupersetOf(indexes))
                        throw new InvalidDataException("Avatar conversion source action indexes do not match its conversion rows");
                }
            }
            string strings=Block(script,"string data");
            if(strings.Length!=0&&!Regex.IsMatch(strings,@"^(?:`[^`]*`\s*)+$",RegexOptions.CultureInvariant))
                throw new InvalidDataException("Action source string-data block is malformed");
            var data=script.Fields.Where(field=>field.Name is "int data" or "/int data").ToArray();
            if(data.Length!=0)
            {
                var fields=script.Fields.ToArray();
                // Native052F0FA3 reads I32 until a non-integer token; this PVF also uses
                // a repeated empty [int data] marker to terminate that same resource list.
                if(data.Length!=2||data[0].Name!="int data"||data[1].Value.Length!=0
                    ||Array.IndexOf(fields,data[1])!=Array.IndexOf(fields,data[0])+1)
                    throw new InvalidDataException("Action source integer-data block is incomplete");
                SignedList(data[0].Value);
            }
        }
        if(script.Fields.Any(field=>field.Name=="use action packet")&&script.Section("use action packet") is not ("0" or "1"))
            throw new InvalidDataException("Action source use-packet flag is outside the verified boolean grammar");
        string places=Block(script,"action usable place");
        if(places.Length!=0&&!Regex.IsMatch(places,@"^(?:`\[(?:village|seria room|dont use assult)\]`\s*)+$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Action source use-place list is outside the verified resource grammar");
        string materials=Block(script,"need material");
        if(materials.Length!=0)
        {
            var values=SignedList(materials);
            if(values.Length%2!=0||values.Any(value=>value<=0)
                ||Enumerable.Range(0,values.Length/2).Select(index=>values[index*2]).Distinct().Count()!=values.Length/2)
                throw new InvalidDataException("Action source NPC materials are invalid or duplicated");
        }
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
        return true;
    }

    private static bool RequireRaidSkinStorage(uint id,GiftResourceScript script)
    {
        if(id==490021214)
        {
            string[] ozmaFields=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","value",
                "icon","field image","stackable type","move wav","action type","/action type","action target","action expiration info",
                "action usable place","/action usable place","stack limit"];
            if(script.Fields.Any(f=>!ozmaFields.Contains(f.Name))
                ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
                ||Block(script,"action type",true)!="`[add skin storage]` 50008"
                ||script.Section("attach type")!="`[trade]`"||script.Section("action target")!="`[character]`"
                ||script.Section("action expiration info")!="`[unlimit]`"||script.Section("stackable type")!="`[waste]` 0"
                ||script.Section("minimum level")!="1"||script.Section("value")!="0"||script.Section("stack limit")!="1"
                ||Block(script,"usable job",true)!="`[all]`"||Block(script,"action usable place",true)!="`[village]`")
                throw new InvalidDataException("Raid skin voucher differs from its permanent character unlock declaration");
            return true;
        }
        bool cutIn=id==490020090;
        string[] display=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","icon","icon mark","field image",
            "stackable type","move wav","action type","/action type","action target","action expiration info","action usable place","/action usable place",
            "purchase limit","/purchase limit","need material","/need material"];
        string[] extra=cutIn?["cool time","cooltime group","effect maintenance","cooltime maintenance"]:["value"];
        string[] places=cutIn?["`[village]`","`[village]` `[seria room]`"]:["`[village]` `[seria room]`"];
        if(script.Fields.Any(f=>!display.Contains(f.Name)&&!extra.Contains(f.Name))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1&&g.Key is not ("action usable place" or "/action usable place"))
            ||!script.Fields.Where(f=>f.Name=="action usable place").Select(f=>f.Value).SequenceEqual(places)
            ||script.Fields.Count(f=>f.Name=="/action usable place"&&f.Value.Length==0)!=places.Length
            ||Block(script,"action type",true)!=(cutIn?"`[add skin storage]` 430000157":"`[add skin storage]` 440000001")
            ||script.Section("attach type")!=(cutIn?"`[account]`":"`[trade]`")||script.Section("action target")!="`[character]`"
            ||script.Section("action expiration info")!="`[unlimit]`"||script.Section("stackable type")!="`[waste]` 0"
            ||script.Section("minimum level")!="1"||Block(script,"usable job",true)!="`[all]`"
            ||Block(script,"need material",true)!=(cutIn?"10319559 150":"490018223 200")
            ||Block(script,"purchase limit",true)!=(cutIn?"`account` `accumulate` 1":"`character` `accumulate` 1"))
            throw new InvalidDataException("Raid skin voucher differs from its permanent character unlock declaration");
        return true;
    }

    internal static bool RequireSkinStorage(GiftResourceScript script,bool client110Font=false)
    {
        // The May2021 damage-font tokens store an ordinary consumable. The
        // permanent character unlock is later use data, not the token's expiry.
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","weight","icon","icon mark","stack limit","stackable type","move wav","expiration date",
            "action type","/action type","action target","action usable place","/action usable place","action expiration info"];
        string actionText=Block(script,"action type",true);
        var places=script.Fields.Where(field=>field.Name is "action usable place" or "/action usable place").ToArray();
        // The matched Summer2021 completion token400000038 appends the broader
        // ordinary-town source list after its original village block. Preserve
        // both raw blocks; acquiring the intact token does not execute its use.
        bool repeatedTownPlaces=(client110Font||actionText=="`[add skin storage]` 400000038")&&places.Length==4
            &&places[0].Name=="action usable place"&&places[0].Value=="`[village]`"
            &&places[1].Name=="/action usable place"&&places[1].Value.Length==0&&places[1].Start==places[0].End
            &&places[2].Name=="action usable place"&&places[2].Value=="`[seria room]` `[village]` `[dont use assult]`"
            &&places[3].Name=="/action usable place"&&places[3].Value.Length==0&&places[3].Start==places[2].End;
        if(script.Fields.Any(field=>!fields.Contains(field.Name,StringComparer.Ordinal))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1
                &&!(repeatedTownPlaces&&group.Key is "action usable place" or "/action usable place")))
            throw new InvalidDataException("Skin-storage source contains unsupported or repeated acquisition metadata");
        var action=Regex.Match(actionText,@"^`\[add skin storage\]`\s+([1-9]\d*)$",RegexOptions.CultureInvariant);
        if(!action.Success||!int.TryParse(action.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _)
            ||script.Section("stackable type")!="`[waste]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"
            ||script.Section("action target")!="`[character]`"||script.Section("action expiration info")!="`[unlimit]`"
            ||!repeatedTownPlaces&&Block(script,"action usable place",true)!="`[village]`")
            throw new InvalidDataException("Skin-storage source requires its complete permanent character-use definition");
        return true;
    }

    private static bool RequireClient110Background(GiftResourceScript script)
    {
        string[] fields=["name","name2","explain","flavor text","grade","rarity","usable job","/usable job",
            "attach type","minimum level","weight","icon","icon mark","icon marks","/icon marks","field image","stack limit","stackable type","move wav",
            "expiration date","action type","/action type","action expiration info","action usable place","/action usable place",
            "need material","/need material","item category","/item category","purchase limit","/purchase limit"];
        if(script.Fields.FirstOrDefault(field=>!fields.Contains(field.Name,StringComparer.Ordinal)) is {} unsupported)
            throw new InvalidDataException("110CN background source metadata is unsupported: "+unsupported.Name);
        if(script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1))
            throw new InvalidDataException("110CN background source repeats acquisition metadata");
        var action=Regex.Match(Block(script,"action type",true),@"\A`\[change bg select character\]`\s+1\s+([0-9]+)\z");
        if(!action.Success||!ushort.TryParse(action.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort id)||id>short.MaxValue
            ||script.Section("attach type")!="`[account]`"||script.Section("minimum level")!="1"||Block(script,"usable job",true)!="`[all]`"
            ||script.Section("stackable type")!="`[waste]` 0"||script.Section("action expiration info")!="`[unlimit]`"
            ||!Regex.IsMatch(Block(script,"action usable place",true),@"\A`\[(?:village|seria room|dont use assult)\]`(?:\s+`\[(?:village|seria room|dont use assult)\]`)*\z"))
            throw new InvalidDataException("110CN background requires a permanent, account-bound town unlock");
        if(Block(script,"item category") is not ("" or "`event`")
            ||script.Fields.Any(field=>field.Name=="field image"&&!Regex.IsMatch(field.Value,@"\A`[^\x60\r\n]+\.img`\s+[0-9]+\z")))
            throw new InvalidDataException("110CN background visual item metadata is unsupported");
        if(Block(script,"need material") is {Length:>0} materials)
        {
            uint[] values=GiftResourceScript.Integers(materials);
            if(values.Length%2!=0||values.Any(value=>value is 0 or >int.MaxValue)
                ||values.Where((_,index)=>index%2==0).Distinct().Count()!=values.Length/2)
                throw new InvalidDataException("110CN background material rows are invalid");
        }
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
        return true;
    }

    private static bool RequireFestivalExchangeAction(GiftResourceScript script,bool background)
    {
        string[] common=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","icon","icon mark","stack limit","stackable type","move wav","expiration date",
            "action type","/action type","action usable place","/action usable place","need material","/need material"];
        string[] specific=background?["weight","action expiration info","item category","/item category","purchase limit","/purchase limit"]
            :["cool time","daily purchase limit"];
        if(script.Fields.Any(field=>!common.Contains(field.Name,StringComparer.Ordinal)&&!specific.Contains(field.Name,StringComparer.Ordinal))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Festival exchange action has unsupported or repeated acquisition metadata");
        string action=Block(script,"action type",true),place=Block(script,"action usable place",true);
        if(script.Section("attach type")!="`[account]`"||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"
            ||script.Section("stackable type")!=(background?"`[waste]` 0":"`[etc]` 1")
            ||action!=(background?"`[change bg select character]` 1 3":"`[emblem move]`")
            ||place!=(background?"`[village]`":"`[seria room]` `[village]` `[dont use assult]`")
            ||(background?script.Section("action expiration info")!="`[unlimit]`"||Block(script,"item category",true)!="`event`"
                :script.Section("cool time")!="1000"))
            throw new InvalidDataException("Festival exchange action differs from its complete intact source contract");
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
        return true;
    }

    private static bool RequireEquipmentPeriodChange(GiftResourceScript script,bool isClient110=false)
    {
        // The May2021 epic-design reward acquires an ordinary etc0 source.
        // Socket and amalgamation markers govern the later target conversion;
        // they are not fresh-instance sockets or another item detail owner.
        const string actionName="`[equipment item period change]`";
        if(isClient110)
        {
            string c110Action=Block(script,"action type",true);
            if(!c110Action.StartsWith(actionName+" ",StringComparison.Ordinal))
                throw new InvalidDataException("Equipment-period source action is incomplete");
            int[] c110Pairs=SignedList(c110Action[actionName.Length..].Trim());
            if(c110Pairs.Length==0||c110Pairs.Length%2!=0||c110Pairs.Any(value=>value<=0))
                throw new InvalidDataException("Equipment-period source conversion tuples are invalid");
            if(script.Section("stackable type") is not ("`[etc]` 0" or "`[etc]` 1" or "`[waste]` 0"))
                throw new InvalidDataException("Equipment-period source stackable type is unsupported");
            return true;
        }
        string[] markers=["item period change amalgamation copy","maintain socket stat"];
        if(script.Fields.Any(field=>!Fields.Contains(field.Name)&&!markers.Contains(field.Name,StringComparer.Ordinal)
                &&!(field.Name=="hide booster info"&&field.Value=="1"))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1)
            ||markers.Any(marker=>script.Fields.Count(field=>field.Name==marker)!=1||script.Section(marker).Length!=0)
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`")
            throw new InvalidDataException("Equipment-period source differs from its complete ordinary acquisition contract");
        string action=Block(script,"action type",true);
        if(!action.StartsWith(actionName+" ",StringComparison.Ordinal))
            throw new InvalidDataException("Equipment-period source action is incomplete");
        int[] pairs=SignedList(action[actionName.Length..].Trim());
        int[] limits=SignedList(Block(script,"stackable action limit indexes",true));
        if(pairs.Length%2!=0||limits.Length%2!=0||pairs.Any(value=>value<=0)
            ||limits.Where((_,index)=>index%2==0).Any(value=>value<=0)
            ||limits.Where((_,index)=>index%2==1).Any(value=>value!=1))
            throw new InvalidDataException("Equipment-period source conversion or limit tuples are invalid");
        var sources=pairs.Where((_,index)=>index%2==0).ToHashSet();
        int[] limited=limits.Where((_,index)=>index%2==0).ToArray();
        if(limited.Distinct().Count()!=limited.Length||!sources.SetEquals(limited))
            throw new InvalidDataException("Equipment-period source limit identities differ from its complete conversion rows");
        if(script.Fields.Any(field=>field.Name=="string data"))_ = Block(script,"string data",true);
        LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script);
        return true;
    }

    private static string Block(GiftResourceScript script,string name,bool required=false)
    {
        var fields=script.Fields.ToArray();var starts=fields.Where(field=>field.Name==name).ToArray();
        var ends=fields.Where(field=>field.Name=="/"+name).ToArray();
        if(starts.Length==0&&ends.Length==0&&!required)return "";
        if(starts.Length!=1||ends.Length!=1||starts[0].Value.Length==0||ends[0].Value.Length!=0
            ||Array.IndexOf(fields,ends[0])!=Array.IndexOf(fields,starts[0])+1)
            throw new InvalidDataException("Action source block is absent, duplicated or incomplete: "+name);
        return starts[0].Value;
    }

    private static int[] SignedList(string value)
    {
        if(!Regex.IsMatch(value,@"^[+-]?\d+(?:\s+[+-]?\d+)*$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Action source integer-list grammar is invalid");
        string[] values=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(values.Length>65536)throw new InvalidDataException("Action source integer list exceeds its acquisition bound");
        return values.Select(text=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int result)
            ?result:throw new InvalidDataException("Action source integer exceeds native signed I32")).ToArray();
    }
}
