using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalFestivalPurchaseBonusThreshold(uint PurchaseCount,ImmutableArray<LocalCashBonus> Rewards);
public sealed record LocalFestivalPurchaseBonusTail(uint FromPurchaseCount,ImmutableArray<LocalCashBonus> Rewards);
public sealed record LocalFestivalPurchaseBonusDefinition(uint Campaign,ImmutableArray<LocalFestivalPurchaseBonusThreshold> Thresholds)
{
    public LocalFestivalPurchaseBonusTail? Tail {get;init;}
}

public static class LocalFestivalPurchaseBonusRules
{
    // A separate account namespace; no native cash-limit or NPC-limit projection.
    public static uint Counter(uint campaign)=>campaign is >0 and <=ushort.MaxValue?0x40000000u|campaign
        :throw new InvalidDataException("Festival purchase campaign identity is invalid");
    public static bool IsCounter(uint key)=>key is >=0x40000001u and <=0x4000ffffu;

    public static void RequireOffer(LocalCashOffer offer)
    {
        if(offer.FestivalBonus is null)return;
        if(offer.Cera==0||offer.Gold!=0||offer.NativeFreePointOnly||offer.CharacterSlot is not null||offer.BattlePass is not null
            ||offer.Premium is not null||offer.SkillStyle is not null||offer.NameTag is not null||offer.RevivalCoins||offer.PetTemplate is not null
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0
            ||IsCounter(offer.AccountRestriction))
            throw new InvalidDataException("Festival purchase bonus requires a paid ordinary product");
        Validate(offer.FestivalBonus);
    }

    public static (uint Counter,LocalCashPurchaseCount Purchase,ImmutableArray<LocalCashBonus> Rewards) Advance(
        LocalFestivalPurchaseBonusDefinition definition,ImmutableDictionary<uint,LocalCashPurchaseCount> purchases)
    {
        Validate(definition);uint counter=Counter(definition.Campaign);
        if(purchases is null)throw new InvalidDataException("Festival account purchase history is absent");
        uint previous=0;
        if(purchases.TryGetValue(counter,out var saved))
        {
            if(saved is null||saved.PeriodStart!=1||saved.Count==0)
                throw new InvalidDataException("Festival lifetime purchase counter is invalid");
            previous=saved.Count;
        }
        uint count=checked(previous+1);var rewards=ImmutableArray.CreateBuilder<LocalCashBonus>();
        foreach(var threshold in definition.Thresholds)
            if(threshold.PurchaseCount==count)rewards.AddRange(threshold.Rewards);
        if(definition.Tail is {} tail&&count>=tail.FromPurchaseCount)rewards.AddRange(tail.Rewards);
        return(counter,new(1,count),rewards.ToImmutable());
    }

    public static bool Same(LocalFestivalPurchaseBonusDefinition left,LocalFestivalPurchaseBonusDefinition right)
        =>left.Campaign==right.Campaign&&left.Thresholds.Length==right.Thresholds.Length
            &&left.Thresholds.Zip(right.Thresholds).All(pair=>pair.First.PurchaseCount==pair.Second.PurchaseCount
                &&pair.First.Rewards.SequenceEqual(pair.Second.Rewards))
            &&(left.Tail is null?right.Tail is null:right.Tail is {} tail&&left.Tail.FromPurchaseCount==tail.FromPurchaseCount
                &&left.Tail.Rewards.SequenceEqual(tail.Rewards));

    private static void Validate(LocalFestivalPurchaseBonusDefinition definition)
    {
        _=Counter(definition.Campaign);
        if(definition.Thresholds.IsDefault||definition.Thresholds.IsEmpty&&definition.Tail is null
            ||definition.Thresholds.Any(row=>row is null||row.PurchaseCount==0||!ValidRewards(row.Rewards))
            ||definition.Thresholds.Select(row=>row.PurchaseCount).Distinct().Count()!=definition.Thresholds.Length
            ||definition.Tail is {} tail&&(tail.FromPurchaseCount==0||!ValidRewards(tail.Rewards)))
            throw new InvalidDataException("Festival purchase reward table is incomplete or ambiguous");
    }
    private static bool ValidRewards(ImmutableArray<LocalCashBonus> rewards)=>!rewards.IsDefaultOrEmpty
        &&rewards.All(row=>row is not null&&row.TemplateId is >0 and <uint.MaxValue&&row.Count>0);
}
