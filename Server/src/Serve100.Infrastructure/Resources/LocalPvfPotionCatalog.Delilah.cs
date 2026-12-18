using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfPotionCatalog
{
    private static LocalPotionDefinition DelilahPotion(LocalItemTemplate template,string definition)
    {
        var script = new GiftResourceScript(definition);
        string[] metadata = ["name","explain","grade","rarity","weight","icon","field image","move wav","stack limit",
            "attach type","usable job","/usable job","minimum level","stackable type","expert type","sub type","cool time",
            "cooltime group","summon npc","limit dungeon","/limit dungeon","item category","/item category"];
        uint[] dungeons = GiftResourceScript.Integers(script.Section("limit dungeon"));
        if (!LocalItemRules.ValidTemplate(template) || template.Kind != LocalItemKind.Stackable || template.FirstBagSlot != 65
            || template.MinimumLevel != LocalDungeonMerchantSummons.MinimumLevel || template.UsableJobs != ushort.MaxValue
            || template.ResourceExpiration is not null || template.RelativeLifetimeSeconds != 0 || template.DailyDeletion
            || template.WeeklyDeletionDay is not null || template.FatigueTimeMonthlyDeletion || template.InitialSealed
            || script.Fields.Any(field=>!metadata.Contains(field.Name)) || script.Fields.GroupBy(field=>field.Name).Any(rows=>rows.Count()!=1)
            || script.Section("attach type") != "`[free]`" || script.Section("usable job") != "`[all]`"
            || script.Section("minimum level") != "45" || script.Section("stackable type") != "`[waste]` 0"
            || script.Section("expert type") != "`[doll_controller]`" || script.Section("sub type") != "2"
            || script.Section("summon npc") != "1000" || script.Section("cool time") != "300000" || script.Section("cooltime group") != "100"
            || script.Section("item category") != "`disible limit dungeon`"
            || dungeons.Length != LocalDungeonMerchantSummons.Dungeons.Count
            || !LocalDungeonMerchantSummons.Dungeons.SetEquals(dungeons))
            throw new InvalidDataException("Delilah potion has an unsupported effect or resource permission");
        foreach (string name in new[] {"usable job","limit dungeon","item category"})
        {
            int at = script.Fields.ToList().FindIndex(field=>field.Name==name);
            if (at < 0 || at + 1 >= script.Fields.Count || script.Fields[at+1].Name != "/"+name || script.Fields[at+1].Value.Length != 0)
                throw new InvalidDataException("Delilah potion has an incomplete resource block");
        }
        return new(template.TemplateId,template.ResourceHash,template.MinimumLevel,byte.MaxValue,template.UsableJobs,null,null,
            LocalDungeonMerchantSummons.DurationMilliseconds,LocalPotionNativeApcSummon.SharedCooldownGroup)
        {
            AcquisitionTemplate = template,
            NativeDelilahSummon = true,
            Dungeons = LocalDungeonMerchantSummons.Dungeons
        };
    }
}
