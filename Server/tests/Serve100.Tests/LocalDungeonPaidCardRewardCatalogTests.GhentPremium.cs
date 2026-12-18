using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonPaidCardRewardCatalogTests
{
    private const string PremiumSource="[dungeon premium card reward]\n100000002 10313918 500 50000\n[/dungeon premium card reward]";
    private const string PremiumBooster="[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 10312874 60000 2 10312874 35000 3 10312874 5000 4\n[/etc]\n[/booster info]";
    private static LocalItemTemplate PremiumMaterial()=>new(10312874,LocalItemKind.Stackable,121,176,ushort.MaxValue,
        9999999,0,1,ushort.MaxValue,CommonHash);
    private sealed class PremiumFallback:ILocalDungeonPaidCardRewardCatalog
    {
        public int Calls;
        public string Hash=>CommonHash;
        public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)
        {Calls++;return new("SyntheticFallback/v1",Hash,0,0,[],"not-created");}
    }
    private static LocalDungeonDefinition PremiumDefinition()=>Definition() with {Id=100000002,SelectableDifficulties=[0,1]};
    private static Task GhentPremiumPlan()
    {
        Check.Equal(500,Enumerable.Range(0,10000).Count(ticket=>LocalGhentPremiumCardRewardCatalog.Hit((uint)ticket,500)));
        Check.True(LocalGhentPremiumCardRewardCatalog.Hit(499,500));Check.True(!LocalGhentPremiumCardRewardCatalog.Hit(500,500));
        Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Hit(10000,500));
        var fallback=new PremiumFallback();var definition=PremiumDefinition();
        var catalog=LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource,PremiumBooster,PremiumMaterial(),[definition],fallback);
        Check.Equal(500U,catalog.Chance);Check.Equal(50000U,catalog.Cost);
        bool found=false,miss=false;
        for(uint seed=0;seed<256;seed++)
        {
            var run=Run(definition,100,seed);var plan=catalog.Plan(run,4);
            Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(run,4)));
            if(!plan.Surprise){miss=true;continue;}
            found=true;Check.Equal(50000U,plan.Cost);Check.Equal(0U,plan.Gold);
            Check.Equal(LocalGhentPremiumCardRewardCatalog.Policy,plan.Policy);
            var item=plan.Items.Single();Check.True(item.Count is >=2 and <=4);Check.Equal(item.Count,item.StackCount!.Value);
            Check.Equal(PremiumMaterial(),item.Template);Check.Equal(0U,item.Attributes.QualitySeed);
            Check.Equal((ushort)0,item.Attributes.Durability);LocalDungeonSettlementRules.ValidatePaidPlan(plan);
        }
        Check.True(found&&miss);
        var never=LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource.Replace("500 50000","0 50000"),PremiumBooster,PremiumMaterial(),[definition],fallback);
        var changed=LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource.Replace("500 50000","0 50001"),PremiumBooster,PremiumMaterial(),[definition],fallback);
        Check.True(never.Plan(Run(definition),4).ResourceHash!=changed.Plan(Run(definition),4).ResourceHash);
        Check.True(!never.Plan(Run(definition),4).Surprise);Check.Equal(0U,never.Plan(Run(definition),4).Cost);
        int calls=fallback.Calls;catalog.Plan(Run(Definition()),4);Check.Equal(calls+1,fallback.Calls);
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition) with {DungeonCleared=false},4));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition),0));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition with {ResourceHash=ClearHash}),4));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition with {DisableClearReward=true}),4));
        // The added optional fields must not change any pre-existing receipt JSON.
        var oldItem=new LocalDungeonPaidCardItemReward(PremiumMaterial() with {Kind=LocalItemKind.Equipment},new(1,0),new byte[119].ToImmutableArray(),[]);
        var oldPlan=new LocalDungeonPaidCardRewardPlan("legacy",CommonHash,10,0,[oldItem]);
        string json=JsonSerializer.Serialize(oldPlan);
        Check.True(!json.Contains("StackCount")&&!json.Contains("Surprise")&&!json.Contains("\"Count\""));
        Check.Equal(json,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalDungeonPaidCardRewardPlan>(json)));
        return Task.CompletedTask;
    }
    private static Task GhentPremiumMalformed()
    {
        var definition=PremiumDefinition();var fallback=new PremiumFallback();
        foreach(string source in new[]{PremiumSource.Replace("500 50000","10001 50000"),PremiumSource.Replace("500 50000","500 0"),
            PremiumSource.Replace("10313918","10313919"),PremiumSource.Replace("500 50000","500"),
            PremiumSource.Replace("[/dungeon premium card reward]","100000002 10313918 500 50000\n[/dungeon premium card reward]")})
            Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(source,PremiumBooster,PremiumMaterial(),[definition],fallback));
        foreach(string booster in new[]{PremiumBooster.Replace("60000 2","0 2"),PremiumBooster.Replace("60000 2","60000 0"),
            PremiumBooster.Replace("10312874 35000","10312875 35000"),PremiumBooster.Replace("[booster]","[smart drop]"),
            PremiumBooster.Replace("[etc]","[job]\n1\n[etc]")})
            Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource,booster,PremiumMaterial(),[definition],fallback));
        foreach(var template in new[]{PremiumMaterial() with {AccountCommonInventory=true},PremiumMaterial() with {RelativeLifetimeSeconds=60},
            PremiumMaterial() with {TemplateId=1},PremiumMaterial() with {DailyDeletion=true}})
            Check.Throws<InvalidDataException>(()=>LocalGhentPremiumCardRewardCatalog.Parse(PremiumSource,PremiumBooster,template,[definition],fallback));
        return Task.CompletedTask;
    }
}
