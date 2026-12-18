using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only acquisition evidence for the reviewed legacy quest box.</summary>
public sealed class LocalCondensedChaosLegacyRecovery
{
    private const string ReviewedArchive="5480B0C2985738A3923169B24B946D98F738D881C62F254B9D9124068A209542";
    private const string ReviewedBox="5502661C9F898E7DF449A374AF76BD0CC7B7A37804CD631A374CBE0F104E2210";
    private static readonly LocalCondensedChaosLegacyRecovery Empty=new(ImmutableDictionary<uint,LocalItemTemplate>.Empty);
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    private LocalCondensedChaosLegacyRecovery(ImmutableDictionary<uint,LocalItemTemplate> templates)=>_templates=templates;
    public static LocalCondensedChaosLegacyRecovery Prepare(PvfResourceProvider resources,string? verifiedProviderSha256)
    {
        // The whole reviewed archive binds the offline enumeration: only three
        // stackables have both restrictions, and only this exact quest box has
        // any of its25 original Ozma candidates. Unknown/custom archives have
        // no automatic historical acquisition classification.
        if(!ReviewedArchive.Equals(verifiedProviderSha256,StringComparison.OrdinalIgnoreCase))return Empty;
        try
        {
            if(!ReviewedArchive.Equals(resources.VerifiedSourceSha256,StringComparison.OrdinalIgnoreCase))return Empty;
            var gifts=new LocalPvfGiftBoxCatalog(resources);gifts.Prepare([490021465]);
            var gift=gifts.Get(490021465);
            if(gift is not {SelectionCount:1,SetEpicExchangeInstanceType:true,SetDisjointInstanceType:true,SetBanTransportStone:true}
                ||gift.Template.ResourceHash!=ReviewedBox||gift.Categories.Length!=5)return Empty;
            var rewards=gift.Categories.SelectMany(category=>category.Rewards).ToArray();
            if(rewards.Length!=25||rewards.Select(reward=>reward.TemplateId).Distinct().Count()!=25
                ||gift.Categories.Any(category=>category.UnavailableReason is not null||category.Rewards.Length!=5)
                ||rewards.Any(reward=>reward.Count!=1||reward.SpecialProduct is not null||reward.Wallet is not null
                    ||reward.UnavailableReason is not null||reward.Template is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,MinimumLevel:100} template
                    ||!LocalOzmaFilmVariants.SupportsSlot(template.WornSlot)||!LocalItemRules.ValidTemplate(template)))return Empty;
            return new(rewards.ToImmutableDictionary(reward=>reward.TemplateId,reward=>reward.Template!));
        }
        catch(Exception error) when(error is InvalidDataException or IOException)
        {return Empty;}
    }
    public LocalItemAsset Restore(LocalItemAsset row)
    {
        if(row.Attributes.EpicExchangeInstance||!row.Attributes.DisjointRestricted||!row.Attributes.BanTransportStone
            ||row.InstanceId==Guid.Empty||row.Count!=1||row.Raw119.IsDefault||row.Raw119.Length!=119
            ||row.Detail.IsDefault||!row.Detail.IsEmpty||row.Attributes.QualitySeed is 0 or >=999999999
            ||row.Attributes.Durability>row.Template.MaximumDurability||row.Attributes.Binding!=0
            ||row.Attributes.Amalgamation is not null||row.Attributes.Mythology is not null||row.Attributes.Selection is not null
            ||row.Attributes.TitleEnchant is not null||row.Attributes.MagicSeal is not null||row.Attributes.Inherited
            ||row.Attributes.InitialAmplification||!_templates.TryGetValue(row.Template.TemplateId,out var prepared))return row;
        // The sole permitted template difference is the optional acquisition
        // capability introduced after these legacy boxes had been opened.
        var comparable=row.Template.OzmaFilmVariants is null?row.Template with {OzmaFilmVariants=prepared.OzmaFilmVariants}:row.Template;
        if(comparable!=prepared||!LocalEquipmentCraftRules.Ordinary(row with {Template=comparable}))return row;
        // No SQL, raw-core patch, reroll, template reinterpretation or UID change.
        // This same view is used by login, ordinary reads and locked re-reads;
        // a subsequent normal transaction may persist its restored typed fact.
        return row with {Attributes=row.Attributes with {EpicExchangeInstance=true}};
    }
}
