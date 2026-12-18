using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Prepared server resource facts only. These methods must never parse resources or access storage.</summary>
public interface ILocalAssetCarryPolicy
{
    long GoldCarryLimit(byte level);
    long ItemWeight(uint templateId);
}

public sealed record LocalAssetCarryLimits(ILocalAssetCarryPolicy Policy,long MaximumWeight,ILocalWeiyangOddCatalog? WeiyangOddCatalog=null);
public enum LocalAssetLimitKind { Gold,Weight }

public static class LocalAssetCarryingRules
{
    // Local inherited weight units; the native stat scaling is a separate compatibility question.
    // 仅在本服 110 进程启动时启用，不改写已保存的角色属性。
    public static bool Private110 { get; set; }
    public static long BaseWeight(LocalCharacterStats stats)=>Private110?5_000_000:stats.Get("inventory_limit");
    public const long ExpansionWeightPerStage=10000;
    public static long MaximumWeight(LocalCharacter character,LocalAssetsSnapshot assets,ILocalWeiyangOddCatalog? weiyangOddCatalog=null)
        =>checked(BaseWeight(character.Stats)+assets.BagExpansion/8*ExpansionWeightPerStage
            +LocalWeiyangAttributeRules.InventoryWeightBonus(assets,weiyangOddCatalog??assets.CarryLimits?.WeiyangOddCatalog));
    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalCharacter? nextCharacter=null)
    {
        var limits=before.CarryLimits;
        if(limits is null)return; // Independent fixtures may explicitly omit a resource catalog.
        // An old balance/weight may exceed today's limit. Reading, paying and
        // reducing it remain possible; this operation may not increase it.
        if(next.Gold>before.Gold)
        {
            var character=nextCharacter??account.Selected??throw new LocalEntryLeaseException();
            long goldLimit=LocalGoldExpansionRules.CarryLimit(character,limits.Policy);
            if(goldLimit<0)throw new InvalidDataException("Prepared carrying policy contains a negative limit");
            if(next.Gold>goldLimit&&!LocalGmWalletExecution.IsExactOperatorCredit(account,before,next,nextCharacter)
                &&!LocalGmMaintenanceRules.IsExactOperatorGoldBypass(account,before,next,nextCharacter))
                throw LimitError(LocalAssetLimitKind.Gold);
        }
        // Ground qualifications and progression do not acquire inventory.
        // Shared immutable collections need neither bag scans nor carry stats.
        if(before.Weapons==next.Weapons&&before.Items==next.Items)return;
        var oldBag=Bag(before);var newBag=Bag(next);
        bool quantityGrows=newBag.Any(pair=>pair.Value>oldBag.GetValueOrDefault(pair.Key));
        if(!quantityGrows)return;
        long oldWeight=Weight(oldBag,limits.Policy),newWeight=Weight(newBag,limits.Policy);
        if(newWeight<=oldWeight)return;
        long maximumWeight=nextCharacter is not null?MaximumWeight(nextCharacter,next):limits.MaximumWeight;
        if(maximumWeight<0)throw new InvalidDataException("Prepared carrying policy contains a negative limit");
        if(newWeight>maximumWeight)throw LimitError(LocalAssetLimitKind.Weight);
    }

    public static long Weight(LocalAssetsSnapshot assets)
        =>assets.CarryLimits is {} limits?Weight(Bag(assets),limits.Policy):0;

    private static ImmutableDictionary<uint,long> Bag(LocalAssetsSnapshot assets)
        =>LocalItemRules.All(assets).Where(row=>row.Location==0&&!LocalSharedMaterialRules.IsShared(row)).GroupBy(row=>row.Template.TemplateId)
            .ToImmutableDictionary(group=>group.Key,group=>group.Aggregate(0L,(total,row)=>checked(total+row.Count)));
    private static long Weight(IReadOnlyDictionary<uint,long> quantities,ILocalAssetCarryPolicy policy)
    {
        long total=0;
        foreach(var pair in quantities)
        {
            long unit=policy.ItemWeight(pair.Key);
            if(unit<0)throw new InvalidDataException("Prepared item weight is negative");
            total=checked(total+checked(unit*pair.Value));
        }
        return total;
    }
    private static InvalidDataException LimitError(LocalAssetLimitKind kind)
    {
        var error=new InvalidDataException(kind==LocalAssetLimitKind.Gold
            ?"Carried gold would exceed the prepared level limit":"Carried inventory weight would exceed the character limit");
        error.Data[nameof(LocalAssetLimitKind)]=kind;
        return error;
    }
}
