using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Acquisition only: throwing the item and its scripted encounter effect have a
// separate owner. Never reinterpret arbitrary throw/subtype2 items as materials.
internal static class LocalQuestRewardItems
{
    // Native legacy kind7 uses the ordinary item constructor already verified
    // for intact Battle Pass boxes. These exact quest sources retain their use
    // parameters in PVF; acquiring one does not execute a rune/talisman draw.
    internal static bool RuneBoxSource(uint id,GiftResourceScript script)
    {
        if(id is not (490014161 or 10310786))return false;
        string[] allowed=["name","explain","grade","rarity","usable job","/usable job","attach type",
            "minimum level","weight","price","cool time","icon","field image","stackable type","move wav",
            "action type","/action type","action usable place","/action usable place"];
        bool talisman=id==490014161;
        if(script.Fields.Any(f=>!allowed.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Section("grade")!="1"||script.Section("rarity")!=(talisman?"2":"3")
            ||script.Section("usable job")!="`[all]`"||script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="1"||script.Section("weight")!="1"||script.Section("price")!="0"
            ||script.Section("cool time")!=(talisman?"":"100")||script.Section("stackable type")!="`[legacy]` 0"
            ||script.Section("action type")!=(talisman?"`[rune random box]` 1 3":"`[rune random box]` 0 0")
            ||script.Section("action usable place")!="`[village]`")
            throw new InvalidDataException("Quest rune-box acquisition differs from its frozen ordinary source metadata");
        return true;
    }

    // These PVF collection objects share the ordinary quest-container core.
    // Acquisition/hand-in does not enable scripted use or account containers.
    internal static bool IsCollection(uint id)=>id is 10306388 or 10306389 or 10306390
        or 10312155 or 10164956 or 10164957 or 10164958 or 10164959
        or 10162991 or 10162992 or 10162993 or 10162994;

    internal static LocalItemTemplate Collection(uint id,bool equipment,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["name","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","weight","price","icon","stackable type","move wav"];
        string price=id is 10306388 or 10306389 or 10306390?"0":id==10312155?"300":"";
        if(equipment || !IsCollection(id) || script.Fields.Any(f=>!allowed.Contains(f.Name))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Section("grade")!="1" || script.Section("rarity")!="1"
            ||script.Section("usable job")!="`[all]`" || script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="1" || script.Section("weight")!="10"
            ||script.Section("price")!=price || !System.Text.RegularExpressions.Regex.IsMatch(
                script.Section("stackable type"),@"^`\[quest\]` 2$"))
            throw new InvalidDataException("Collection quest item resource is unsupported");
        var result=new LocalItemTemplate(id,LocalItemKind.Stackable,177,232,ushort.MaxValue,
            uint.MaxValue,0,1,ushort.MaxValue,hash);
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Collection quest item template is invalid");
        return result;
    }

    internal static LocalItemTemplate AlicesSpice(bool equipment,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] allowed=["name","explain","flavor text","grade","rarity","usable job","attach type",
            "minimum level","weight","price","cool time","icon","field image","stackable type",
            "move wav","unlimited waste","int data","stack limit","/usable job","/int data"];
        if(equipment || script.Fields.Any(f=>!allowed.Contains(f.Name))
            ||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Section("stackable type")!="`[throw]` 2"
            ||script.Section("usable job")!="`[all]`" ||script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="0" ||script.Section("unlimited waste")!="1"
            ||script.Section("cool time")!="1500" ||script.Section("weight")!="0" ||script.Section("price")!="0"
            ||Regex.Replace(script.Section("int data"),@"\s+"," ")!="76328 0 0 450 0 100")
            throw new InvalidDataException("Quest spice acquisition resource is unsupported");
        string limit=script.Section("stack limit");
        if(limit.Length!=0)throw new InvalidDataException("Quest spice stack limit differs from the verified resource");
        // Resource minimum0 admits every playable level; the ordinary template
        // minimum is1. Keep the source hash and ordinary consumption core.
        var result=new LocalItemTemplate(10162711,LocalItemKind.Stackable,65,120,ushort.MaxValue,
            uint.MaxValue,0,1,ushort.MaxValue,hash){WeaponQualification=LocalWeaponQualification.None};
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Quest spice template is invalid");
        return result;
    }
}
