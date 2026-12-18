using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalExpertJobMaterial(uint ItemId,uint Count);
public sealed record LocalExpertJobLevel(byte Level,uint Experience,byte MinimumCharacterLevel);
public sealed record LocalExpertJobAutoRecipe(byte Level,uint RecipeId);
public sealed record LocalExpertJobCompoundRate(int LevelDifference,byte SuccessPercent,uint MinimumExperience,uint MaximumExperience);
public sealed record LocalExpertJobMonsterCardExperience(byte Level,ImmutableArray<byte> SuccessRates,byte LegendarySuccessPercent,uint MinimumExperience,uint MaximumExperience);
public sealed record LocalExpertJobRepair(byte Level,uint Gold,ushort MaximumDurability);
public sealed record LocalExpertJobUpgrade(byte Level,uint Gold);
public sealed record LocalExpertJobProductExperience(uint ItemId,uint MinimumExperience,uint MaximumExperience);
public sealed record LocalExpertJobDefinition(byte Job,ushort SkillId,ImmutableArray<LocalExpertJobLevel> Levels,
    ImmutableArray<LocalExpertJobAutoRecipe> AutoRecipes,ImmutableArray<LocalExpertJobCompoundRate> CompoundRates,
    ushort InitialDurability,ImmutableArray<LocalExpertJobRepair> Repairs,ImmutableArray<LocalExpertJobUpgrade> Upgrades,
    ImmutableArray<LocalExpertJobProductExperience> ProductExperience)
{
    public uint? MaximumShopFee {get;init;}
    public ushort EnchantDurabilityReduction {get;init;}
    public byte EnchantDurabilityMinimumLevel {get;init;}
    public ImmutableArray<LocalExpertJobMonsterCardExperience> MonsterCardExperience {get;init;}=[];
    public LocalExpertJobDisassemblyRules? Disassembly {get;init;}
    public ImmutableArray<LocalExpertJobRarityRecipe> RarityRecipes {get;init;}=[];
    public ImmutableArray<uint> OnlySellItems {get;init;}=[];
    public ImmutableArray<uint> GiveUpCosts {get;init;}=[];
    public ImmutableArray<ushort> GiveUpClearQuests {get;init;}=[];
    public ImmutableArray<uint> GiveUpDeleteItems {get;init;}=[];
}
public sealed record LocalExpertJobRarityRecipe(byte Rarity,uint RecipeId,byte RequiredLevel);
public sealed record LocalExpertJobRecipe(uint RecipeId,byte Job,byte RequiredLevel,uint RecipeIndex,
    uint OutputItemId,uint OutputCount,ImmutableArray<LocalExpertJobMaterial> Materials)
{
    public bool IsEnchant {get;init;}
    public byte SubType {get;init;}
    public ImmutableArray<LocalExpertJobMaterial> BeadMaterials {get;init;}=[];
}
public sealed record LocalExpertJobCard(uint CardId,byte Rarity,byte RequiredLevel,uint BeadId,uint RecipeId,
    ImmutableArray<uint> EnchantIndices)
{
    public ImmutableArray<uint> AdditionalRecipeIds {get;init;}=[];
}
public interface ILocalExpertJobCatalog
{
    LocalExpertJobDefinition? FindJob(byte job);
    LocalExpertJobRecipe? FindRecipe(uint recipeId);
    LocalExpertJobRecipe? FindRecipe(byte job,uint recipeIndex);
    LocalExpertJobCard? FindCard(uint cardId);
    LocalExpertJobDisassemblyEquipment? FindDisassemblyEquipment(uint template)=>null;
    LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte equipmentState,Random random,bool selfService=true)=>null;
}
