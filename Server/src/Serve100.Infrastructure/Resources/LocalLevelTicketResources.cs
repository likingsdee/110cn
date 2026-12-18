using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalLevelTicketResources:ILocalLevelTicketCatalog
{
    private ImmutableDictionary<uint,LocalLevelTicketDefinition> _definitions=ImmutableDictionary<uint,LocalLevelTicketDefinition>.Empty;
    public LocalLevelTicketDefinition? GetLevelTicket(uint template)=>_definitions.GetValueOrDefault(template);
    public void Prepare(LocalItemTemplate template,string text,bool isClient110=false)
    {
        if(!IsTicket(text))return;
        try{_definitions=_definitions.SetItem(template.TemplateId,Parse(template,text,isClient110));}
        catch(InvalidDataException){/* Acquisition does not imply a supported use contract. */}
    }
    public static LocalLevelTicketDefinition Parse(LocalItemTemplate template,string text,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        RequireMetadata(script,isClient110);
        var acquired=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(template.TemplateId,false,text,template.ResourceHash,isClient110:isClient110);
        if(!LocalItemRules.ValidTemplate(template)||!LocalItemRules.SameBoxSourceTemplate(template,acquired))
            throw new InvalidDataException("Level ticket differs from its complete acquisition identity");
        uint cap=isClient110?109u:99u;
        return new(template,(byte)Number(script,"maximum level",cap,cap),Number(script,"cool time",0,int.MaxValue));
    }
    internal static bool IsTicket(string text)=>text.Contains("[level up ticket]",StringComparison.Ordinal)
        &&new GiftResourceScript(text).Section("action type")=="`[level up ticket]`";
    internal static bool CanAcquire(GiftResourceScript script,bool isClient110=false)
    {
        if(script.Section("action type")!="`[level up ticket]`")return false;
        try{RequireMetadata(script,isClient110);return true;}catch(InvalidDataException){return false;}
    }
    internal static void RequireMetadata(GiftResourceScript script,bool isClient110=false)
    {
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","attach type","cool time","icon","icon mark",
            "stackable type","move wav","minimum level","maximum level","action type","usable game server type","levelup range","stack limit","impossible contents",
            "expiration date","usable period","daily delete item","weekly delete item","item category"];
        if(!isClient110)
        {
            if(script.Fields.Any(f=>!fields.Contains(f.Name.TrimStart('/'),StringComparer.Ordinal))
                ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))throw new InvalidDataException("Level ticket has unsupported or repeated fields");
            foreach(string field in new[]{"usable job","action type","impossible contents"})
                if(script.Fields.Count(f=>f.Name==field)!=script.Fields.Count(f=>f.Name=="/"+field)||script.Section("/"+field).Length!=0)
                    throw new InvalidDataException("Level ticket block is incomplete");
            if(script.Fields.Any(f=>f.Name=="item category"||f.Name=="/item category")
                &&(script.Section("item category")!="`event`"||script.Fields.Count(f=>f.Name=="item category")!=1
                ||script.Fields.Count(f=>f.Name=="/item category")!=1||script.Section("/item category").Length!=0))
                throw new InvalidDataException("Level ticket event category is invalid");
            if(script.Section("stackable type")!="`[etc]` 1"
                ||script.Section("action type")!="`[level up ticket]`"||script.Section("levelup range")!="1"
                ||script.Section("usable game server type") is not ("" or "-1")
                ||!Regex.IsMatch(script.Section("impossible contents"),@"^(?:`(?:hardcore mode|gift|ban redeemitem)`\s*)*$"))
                throw new InvalidDataException("Level ticket requires an unsupported action, range or server qualification");
        }
        else
        {
            if(script.Section("stackable type")!="`[etc]` 1"
                ||script.Section("action type")!="`[level up ticket]`"||script.Section("levelup range")!="1"
                ||script.Fields.Count(f=>f.Name=="action type")!=1||script.Fields.Count(f=>f.Name=="/action type")!=1
                ||script.Section("/action type").Length!=0||script.Section("usable game server type") is not ("" or "-1")
                ||script.Section("item category") is not ("" or "`event`")
                ||script.Section("action usable place") is not ("" or "`[village]` `[seria room]`" or "`[seria room]` `[village]`")
                ||!Regex.IsMatch(script.Section("impossible contents"),@"^(?:`(?:hardcore mode|gift|ban redeemitem)`\s*)*$"))
                throw new InvalidDataException("Level ticket requires an unsupported action, range or qualification");
        }
        uint cap=isClient110?109u:99u;
        uint minimum=Number(script,"minimum level",1,cap),maximum=Number(script,"maximum level",cap,cap);
        if(minimum==0||maximum<minimum)throw new InvalidDataException("Level ticket level range is invalid");
        Number(script,"cool time",0,int.MaxValue);
    }
    private static uint Number(GiftResourceScript script,string field,uint fallback,uint maximum)
        =>!script.Fields.Any(f=>f.Name==field)?fallback:uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&n<=maximum
            ?n:throw new InvalidDataException("Level ticket scalar is invalid: "+field);
}
