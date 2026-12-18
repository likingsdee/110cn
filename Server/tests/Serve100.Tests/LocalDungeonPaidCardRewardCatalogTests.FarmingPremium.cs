using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    public static IEnumerable<(string,Func<Task>)> FarmingPremiumCases()
    {
        yield return("Farming premium source retains all sixteen weighted branches and creates every complete reward without reroll",FarmingPremiumPools);
        yield return("Farming premium aliases bind actual prepared definitions and preserve Ghent Memory source hashes",FarmingPremiumIdentity);
        yield return("Farming premium source rejects missing duplicate special lifecycle and mismatched complete templates",FarmingPremiumSourceRejects);
    }
    private static readonly (uint Id,uint Count,uint Weight)[] FarmingPremiumChoices=
    [
        (10312874,5,37000),(10312874,6,24000),(10312874,10,1500),
        (10312873,3,15000),(10312873,4,13000),(10312873,5,7940),(10312873,6,1000),
        (10313926,1,500),(10313445,1,10),(10313446,1,10),(10313447,1,10),
        (10313448,1,10),(10313449,1,10),(10313442,1,4),(10313443,1,3),(10313444,1,3)
    ];
    private static LocalItemTemplate FarmingPremiumTemplate(uint id)=>PremiumMaterial() with
        {TemplateId=id,FirstBagSlot=id is 10312873 or 10312874?(ushort)121:(ushort)65,
            LastBagSlot=id is 10312873 or 10312874?(ushort)176:(ushort)120};
    private static string FarmingPremiumSource(uint dungeon,uint chance=10000,uint cost=100000)=>
        "[dungeon premium card reward]\n"+dungeon+" "+(dungeon==100000176?10313919:10313920)+" "+chance+" "+cost+"\n[/dungeon premium card reward]";
    private static string FarmingPremiumBooster(IEnumerable<(uint Id,uint Count,uint Weight)> choices)=>
        "[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 "+
        string.Join(' ',choices.Select(choice=>$"{choice.Id} {choice.Weight} {choice.Count}"))+"\n[/etc]\n[/booster info]";
    private static Task FarmingPremiumPools()
    {
        var templates=FarmingPremiumChoices.Select(choice=>choice.Id).Distinct().Select(FarmingPremiumTemplate).ToArray();
        var definition=PremiumDefinition() with {Id=100000178};var fallback=new PremiumFallback();
        string source=FarmingPremiumSource(100000178),booster=FarmingPremiumBooster(FarmingPremiumChoices);
        var catalog=LocalGhentPremiumCardRewardCatalog.Parse(source,booster,templates,[definition],fallback,100000178);
        Check.True(catalog.WeightsFor(100000178).SequenceEqual(FarmingPremiumChoices));
        Check.Equal(100000L,catalog.WeightsFor(100000178).Sum(choice=>(long)choice.Weight));
        var run=Run(definition,100,17);var plan=catalog.Plan(run,4);
        Check.True(plan.Surprise);Check.Equal(100000U,plan.Cost);Check.Equal(0U,plan.Gold);
        Check.Equal("LocalCryptOfPainResourcePremium/v1",plan.Policy);
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,4)));
        // Force each original item/quantity as the sole valid weighted branch.
        // This verifies rare booster/recipe instances directly, without relying
        // on a statistical test eventually drawing their small original weights.
        foreach(var choice in FarmingPremiumChoices)
        {
            var template=templates.Single(row=>row.TemplateId==choice.Id);
            var single=LocalGhentPremiumCardRewardCatalog.Parse(source,FarmingPremiumBooster([choice]),[template],[definition],fallback,100000178);
            var reward=single.Plan(run,4);var item=reward.Items.Single();
            Check.True(reward.Surprise);Check.Equal(100000U,reward.Cost);
            Check.Equal(choice.Id,item.Template.TemplateId);Check.Equal(choice.Count,item.Count);Check.Equal(template,item.Template);
            Check.Equal(0U,item.Attributes.QualitySeed);Check.Equal((ushort)0,item.Attributes.Durability);
            LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        }
        Check.Equal(0,fallback.Calls);
        var never=LocalGhentPremiumCardRewardCatalog.Parse(FarmingPremiumSource(100000178,0),booster,templates,[definition],fallback,100000178);
        var miss=never.Plan(run,4);Check.True(!miss.Surprise);Check.Equal(0U,miss.Cost);Check.Equal(1,fallback.Calls);
        Check.Equal("LocalCryptOfPainResourcePremium/v1;ordinary=SyntheticFallback/v1",miss.Policy);
        return Task.CompletedTask;
    }
    private static Task FarmingPremiumIdentity()
    {
        var definition=PremiumDefinition();var fallback=new PremiumFallback();
        var ghent=LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource,PremiumBooster,PremiumMaterial(),[definition],fallback);
        string oldGhent="LocalGhentResourcePremium/v1\n"+PremiumSource+"\n"+PremiumBooster+"\n"+CommonHash+"\n"+definition.ResourceHash;
        Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldGhent))),ghent.Hash);
        string memorySource="[dungeon premium card reward]\n100000177 10313919 10000 70000\n[/dungeon premium card reward]";
        string booster=FarmingPremiumBooster([(10312874,3,1),(10312873,2,1)]);
        var memoryDefinition=definition with {Id=100000177};
        var crystal=FarmingPremiumTemplate(10312873) with {ResourceHash=ClearHash};
        var memory=LocalGhentPremiumCardRewardCatalog.Parse(memorySource,booster,[PremiumMaterial(),crystal],[memoryDefinition],fallback,100000177);
        string oldMemory="LocalMemoryLandResourcePremium/v1\n"+memorySource+"\n"+booster+"\n"+CommonHash+"\n"+ClearHash+"\n"+memoryDefinition.ResourceHash;
        Check.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldMemory))),memory.Plan(Run(memoryDefinition,100),4).ResourceHash);
        foreach(var (dungeon,policy,counter,cost) in new (uint,string,uint,uint)[]
        {
            (100000176,"LocalMineOfAbyssResourcePremium/v1",100000176,70000),
            (100000178,"LocalCryptOfPainResourcePremium/v1",100000178,100000),
            (100000179,"LocalDarkTempleResourcePremium/v1",100000179,100000),
            (100000180,"LocalDarkTempleResourcePremium/v1",100000179,100000),
            (100000181,"LocalDarkTempleResourcePremium/v1",100000179,100000)
        })
        {
            var actual=definition with {Id=dungeon};
            var catalog=LocalGhentPremiumCardRewardCatalog.Parse(FarmingPremiumSource(dungeon,cost:cost),
                FarmingPremiumBooster([(10312874,5,1)]),[PremiumMaterial()],[actual],fallback,dungeon);
            var reward=catalog.Plan(Run(actual,100),4);
            Check.Equal(policy,reward.Policy);Check.Equal(counter,LocalDungeonSettlementRules.PremiumDungeon(reward));Check.Equal(cost,reward.Cost);
            Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(actual with {ResourceHash=ClearHash},100),4));
            uint other=dungeon==100000180?100000181U:100000180U;
            Check.Throws<InvalidOperationException>(()=>catalog.Plan(Run(actual with {Id=other},100),4));
        }
        return Task.CompletedTask;
    }
    private static Task FarmingPremiumSourceRejects()
    {
        var definition=PremiumDefinition() with {Id=100000180};var fallback=new PremiumFallback();
        string source=FarmingPremiumSource(100000180),booster=FarmingPremiumBooster([(10312874,5,1),(10313442,1,1)]);
        var material=PremiumMaterial();var recipe=FarmingPremiumTemplate(10313442);
        Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(source,booster,[material],[definition],fallback,100000180));
        Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(source,booster,[material,recipe,recipe],[definition],fallback,100000180));
        Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(source,booster,[material,recipe],[definition with {Id=100000179}],fallback,100000180));
        foreach(var invalid in new[]{recipe with {DailyDeletion=true},recipe with {AccountCommonInventory=true},
            recipe with {RelativeLifetimeSeconds=60},recipe with {Kind=LocalItemKind.Equipment}})
            Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(source,booster,[material,invalid],[definition],fallback,100000180));
        return Task.CompletedTask;
    }
}
