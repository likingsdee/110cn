using System.Collections.Immutable;

namespace Serve100.Game;

// The ordinary grant path passes no whitelist. The profession writer only
// supplies the exact bead template after re-running its complete typed plan.
internal static class LocalExpertJobProductRules
{
    internal static bool SupportedBead(LocalItemAsset item,ImmutableHashSet<uint>? templates)
        =>templates?.Contains(item.Template.TemplateId)==true&&item.Template.Kind==LocalItemKind.Stackable
            &&item.Raw119.Length==119&&item.Raw119[18]==item.Attributes.EnchantUpgradeCount
            &&LocalItemRules.OrdinaryNew(item with {Attributes=item.Attributes with {EnchantUpgradeCount=0},Raw119=item.Raw119.SetItem(18,0)});
}
