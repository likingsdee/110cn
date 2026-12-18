using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashAvatarOffer(uint Commodity,LocalSpecialTemplate Template,byte AvatarFlag,
    byte AbilityId,byte PurchaseModel,uint Cera)
{
    public LocalItemTemplate? RequiredVoucher {get;init;}
    public ImmutableArray<LocalItemTemplate> AlternateVouchers {get;init;}=[];
}

public interface ILocalCashAvatarCatalog
{
    LocalAvatarBoxDefinition? FindBox(uint template)=>null;
    LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel);
}

/// <summary>Verified seven-day, thirty-day and permanent socket-free avatars.</summary>
public static partial class LocalCashAvatarRules
{
    public const byte PermanentModel=3;
    public const uint AdvancedVoucher=2681593,RareVoucher=2681594,TimedRareVoucher=490708102;

    public static uint LifetimeSeconds(byte model)=>model switch
    {1=>7*86400u,2=>30*86400u,PermanentModel=>0,_=>throw new InvalidDataException("Cash avatar creation model is unsupported")};

    // Native 04CF7F90 assigns state 14 to these rare SKUs. Advanced state 11
    // and rare state 14 both serialize as flag 1, model 3.
    public static bool RareVoucherCommodity(uint commodity)=>commodity is
            >=166000 and <=166999 or >=216000 and <=216999 or >=266000 and <=266999 or >=316000 and <=316999
            or >=366000 and <=366999 or >=416000 and <=416999 or >=466000 and <=466999 or >=516000 and <=516999
            or >=563000 and <=567999 or >=614000 and <=618999 or >=680000 and <=684999
            or >=750000 and <=754999 or >=850000 and <=854999 or >=950000 and <=954999;

    public static void RequireOffer(LocalCashAvatarOffer offer)
    {
        if(offer.Commodity is 0 or uint.MaxValue || offer.AvatarFlag>1 || offer.AbilityId==byte.MaxValue
            || offer.PurchaseModel is not (1 or 2 or PermanentModel)
            || offer.Template.Kind!=LocalSpecialItemKind.Avatar || !LocalSpecialAssetsRules.ValidTemplate(offer.Template)
            || offer.Template.RelativeLifetimeSeconds!=LifetimeSeconds(offer.PurchaseModel)
            || offer.Template.ResourceExpiration is not null || offer.Template.DailyDeletion || offer.Template.WeeklyDeletionDay is not null
            || offer.Template.InitialSealed || offer.Template.InitialAvatarSocketCount!=0 || offer.Template.InitialAvatarSocketType!=0
            || offer.Template.InitialAvatarSocketLayout is not null)
            throw new InvalidDataException("Cash avatar product, model, ability or complete resource proof is unavailable");
        if(offer.AlternateVouchers.IsDefault || offer.AlternateVouchers.Length>VoucherSources.Count
            || offer.AlternateVouchers.Select(source=>source.TemplateId).Distinct().Count()!=offer.AlternateVouchers.Length
            || offer.AlternateVouchers.Any(source=>offer.RequiredVoucher is not {} primary
                || source.TemplateId==primary.TemplateId || VoucherFamily(source.TemplateId)!=primary.TemplateId
                || source.Kind!=LocalItemKind.Stackable || source.FirstBagSlot!=65 || source.LastBagSlot!=120
                || !source.PvfGiftItem || source.CashPackage || !LocalItemRules.ValidTemplate(source)
                || !VoucherSourcePeriod(source)))
            throw new InvalidDataException("Cash avatar alternative voucher lacks its complete resource qualification");
        if(offer.AvatarFlag==0)
        {
            if(offer.Cera is 0 or >int.MaxValue || offer.RequiredVoucher is not null||!offer.AlternateVouchers.IsEmpty)
                throw new InvalidDataException("Cash avatar purchase requires its full paid quote");
        }
        else if(offer.RequiredVoucher is not {} voucher || offer.Cera!=0 || VoucherModel(voucher.TemplateId)!=offer.PurchaseModel
            || (RareVoucherCommodity(offer.Commodity)?voucher.TemplateId!=RareVoucher
                :voucher.TemplateId is <2681588 or >2681593)
            || offer.Template.WornSlot>(voucher.TemplateId==RareVoucher?7:8)
            || voucher.Kind!=LocalItemKind.Stackable||voucher.FirstBagSlot!=65||voucher.LastBagSlot!=120
            || voucher.CashPackage||!LocalItemRules.ValidTemplate(voucher))
            throw new InvalidDataException("Cash avatar exchange requires its verified product period and voucher");
    }

    public static LocalSpecialAssetGrant Grant(LocalCashAvatarOffer offer,uint? qualitySeed=null)
    {
        if(offer.PurchaseModel!=PermanentModel)throw new InvalidDataException("Timed cash avatar requires the cart's frozen purchase time");
        return Grant(offer,DateTimeOffset.UtcNow,qualitySeed);
    }

    public static LocalSpecialAssetGrant Grant(LocalCashAvatarOffer offer,DateTimeOffset purchaseTime,uint? qualitySeed=null)
    {
        RequireOffer(offer);
        if(purchaseTime.ToUnixTimeSeconds()<=0)throw new InvalidDataException("Cash avatar purchase time is invalid");
        // Share the existing complete special-asset factory: Core11 is the selected
        // ability, Core56/ExpiresAt freeze one absolute deadline, and only the
        // prepared asset transaction allocates the instance and detail identities.
        var product=new LocalAvatarBoxProduct(offer.Template,ImmutableDictionary<byte,ushort>.Empty.Add(offer.AbilityId,offer.Template.UsableJobs))
            {Model=offer.PurchaseModel,ResourcePeriod=offer.Template.RelativeLifetimeSeconds/86400};
        return LocalGiftSpecialRewards.Avatar(product,offer.AbilityId,purchaseTime,qualitySeed);
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashAvatarOffer> offers)
    {
        if(offers.IsDefaultOrEmpty || offers.Length>255)throw new InvalidDataException("Cash avatar purchase batch is invalid");
        return LocalSpecialAssetsRules.PlanGrant(before,offers.Select(offer=>Grant(offer)).ToImmutableArray());
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashAvatarOffer> offers,DateTimeOffset purchaseTime)
    {
        if(offers.IsDefaultOrEmpty || offers.Length>255)throw new InvalidDataException("Cash avatar purchase batch is invalid");
        return LocalSpecialAssetsRules.PlanGrant(before,offers.Select(offer=>Grant(offer,purchaseTime)).ToImmutableArray());
    }
}
