namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public byte GoldExpansion { get; init; }
}
public sealed record LocalGoldExpansionCommand(ushort Seq,byte Stage) : LocalCommerceCommand(Seq);
public sealed record LocalGoldExpansionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

/// <summary>Matched native gold expansion: eight paid stages, independent of the PVF base level table.</summary>
public static class LocalGoldExpansionRules
{
    public const byte MaximumStage=8;
    public const long Cost=5_000_000;
    public static void Validate(byte stage)
    {
        if(stage>MaximumStage)throw new InvalidDataException("Saved gold expansion stage is outside the native range");
    }
    public static long CarryLimit(LocalCharacter character,ILocalAssetCarryPolicy policy)
    {
        byte stage=character.Gameplay.GoldExpansion;Validate(stage);
        return stage==0?policy.GoldCarryLimit(character.Level):(4L+stage*(LocalAssetCarryingRules.Private110?2L:1L))*100_000_000;
    }
    public static LocalGoldExpansionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,byte target)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected!;byte stage=character.Gameplay.GoldExpansion;Validate(stage);
        if(character.Level<60 || target>MaximumStage || target!=stage+1)
            throw new InvalidDataException("Gold expansion requires level60 and exactly the next stage up to eight");
        if(before.Gold<Cost)throw new InvalidDataException("Insufficient gold for gold expansion");
        return new(character with {Gameplay=character.Gameplay with {GoldExpansion=target}},before with {Gold=before.Gold-Cost});
    }
    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var previous=account.Selected!;
        Validate(previous.Gameplay.GoldExpansion);Validate(character.Gameplay.GoldExpansion);
        if(previous.Gameplay.GoldExpansion==character.Gameplay.GoldExpansion)return;
        var plan=Plan(account,before,character.Gameplay.GoldExpansion);
        if(!LocalItemRules.SameAssets(plan.Assets,next)
            || !LocalItemRules.SameProfile(plan.Character.Gameplay,character.Gameplay)
            || (character with {Gameplay=previous.Gameplay})!=previous)
            throw new InvalidDataException("Gold expansion must atomically pay the exact fee and preserve all other facts");
    }
}
