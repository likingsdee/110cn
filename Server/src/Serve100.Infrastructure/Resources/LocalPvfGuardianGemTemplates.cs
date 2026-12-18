using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfGuardianGemTemplates
{
    // Acquisition of the39 guild-gift sources. Enchant/compound effects belong
    // to later use operations; they are resource data, never source-instance detail.
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {
        "name","explain","grade","rarity","usable job","/usable job","attach type","minimum level",
        "value","icon","field image","stackable type","move wav","enchant","/enchant",
        "need material","/need material","stack limit","packagable","open confirm window on use",
        "equipment physical defense","equipment magical defense","attack speed","move speed","cast speed",
        "physical critical hit","magical critical hit","fire attack","water attack","dark attack","light attack","stuck","inventory limit"
    };
    internal static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        if(equipment||!LocalMedalInventory.GuardianGemId(id)
            ||script.Section("stackable type")!="`[flag gem]` 0"||script.Section("packagable")!="0"
            ||script.Section("stack limit")!="1000"||script.Section("minimum level")!="1"
            ||script.Section("usable job")!="`[all]`"||script.Section("attach type")!="`[trade]`"
            ||script.Fields.Any(field=>!Fields.Contains(field.Name)))
            throw new InvalidDataException("Guardian gem requires its verified flag-gem0, packagable0 and ordinary acquisition shape");
        foreach(string field in new[]{"stackable type","packagable","stack limit","minimum level","usable job","attach type"})
            if(script.Fields.Count(row=>row.Name==field)!=1)throw new InvalidDataException("Guardian gem acquisition field is ambiguous");
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,hash)
            {GuardianGem=true,WeaponQualification=LocalWeaponQualification.None};
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Guardian gem template is invalid");
        return template;
    }
}
