namespace Serve100.Game;

public sealed record LocalCharacterSlotOffer(string ResourceHash);

// Native 100: total=A1E7C90, purchased=A1E7CA0, maximum purchased=68.
// This is an account service; the shop icon is not an inventory reward.
public static class LocalCharacterSlots
{
    public const byte BaseCapacity=32,MaximumExpansion=68,MaximumCapacity=100;
    public const uint Commodity=103660,TemplateId=2660239,Cera=2900;
    public const string SourceHash="DD3677EEACE37E8ED32811E868B008F05B656B8F521E6834BF56B91378E2B963";
    public const string Client110SourceHash="1A9320E009174ACE86E50143F6C07A34FF818A041E5FBA52A0685B37FE60F62A";
    public static byte Capacity(LocalAccountPremium state)
    {
        if(state.CharacterSlotExpansion>MaximumExpansion)
            throw new InvalidDataException("Saved character slot expansion exceeds native capacity");
        return checked((byte)(BaseCapacity+state.CharacterSlotExpansion));
    }
    public static void RequireOffer(LocalCashOffer offer)
    {
        if(offer.Commodity!=Commodity||offer.TemplateId!=TemplateId||offer.Count!=1||offer.Cera!=Cera||offer.Gold!=0
            ||offer.CharacterSlot is not {ResourceHash:SourceHash or Client110SourceHash}||offer.SkillStyle is not null||offer.BattlePass is not null
            ||offer.Premium is not null||offer.NativeFreePointOnly||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0
            ||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0||offer.NameTag is not null||offer.PetTemplate is not null
            ||offer.RevivalCoins||offer.AccountRestriction!=0||offer.CharacterRestriction!=0||offer.AccountLimit!=0||offer.CharacterDailyLimit!=0
            ||offer.OriginalCommodity!=0||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty)
            throw new InvalidDataException("Character slot purchase differs from the verified native service");
    }
    public static LocalAccountPremium Buy(LocalAccountPremium state,LocalCashOffer offer)
    {
        RequireOffer(offer);
        if(Capacity(state)>=MaximumCapacity)
            throw new InvalidDataException("Character slot expansion has reached the native maximum");
        return state with {CharacterSlotExpansion=checked((byte)(state.CharacterSlotExpansion+1))};
    }
}
