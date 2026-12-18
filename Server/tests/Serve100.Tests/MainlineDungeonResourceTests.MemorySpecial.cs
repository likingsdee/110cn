using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static void MemorySpecialSource(LocalDungeonCatalog dungeons,LocalGhentSpecialRewardCatalog special,
        LocalGhentPremiumCardRewardCatalog premium)
    {
        const uint id=LocalDungeonSpecialRewardRules.MemoryLand;
        Check.Equal((byte)3,special.DailyLimit(id));Check.Equal(70000U,premium.MemoryLandCost);
        Check.True(special.Weights(1,id).SequenceEqual(new[]{(10313358U,89215U),(10313338U,10785U),(490015896U,30U)}));
        Check.True(special.Weights(2,id).SequenceEqual(new[]{(10313363U,86815U),(10313349U,13185U),(490015897U,50U)}));
        var character=MemoryLandCharacter();character=character with {Gameplay=character.Gameplay with
            {Progression=character.Gameplay.Progression with {GrowType=33}}};
        var owner=Guid.Parse("22222222-2222-2222-2222-222222222222");
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var now=DateTimeOffset.Parse("2026-10-16T13:00:00Z");
        var pool=special.SmartPool(0,1,id);Check.True(pool.Contains(101040585));Check.True(!pool.Contains(101000858));
        var evidence=new List<object>();
        foreach(byte difficulty in new byte[]{1,2})
        {
            var definition=dungeons.GetForCharacter(184,id,character,0,[],difficulty)!;
            var seen=new HashSet<uint>();var premiumSeen=new HashSet<uint>();
            for(uint seed=0;seed<32768;seed++)
            {
                var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,184,[id],definition,seed)
                    {RunId=owner,Room=definition.Start,RewardLevel=100,DungeonCleared=true};
                if(seen.Count<3)
                {
                    var plan=special.Plan(account,assets,run,now)!;
                    if(seen.Add(plan.Container))
                    {
                        Check.Equal(id,plan.DungeonId);Check.Equal((byte)3,plan.Limit);Check.Equal((byte)1,plan.Ordinal);
                        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(special.Plan(account,assets,run,now)));
                        bool epic=plan.Container is 490015896 or 490015897;
                        var material=plan.Items.Single(i=>i.Template.TemplateId==10313057);
                        Check.True(epic?(difficulty==1?material.Count is >=12 and <=14:material.Count is >=15 and <=17):
                            difficulty==1?material.Count is >=9 and <=11:material.Count is >=11 and <=13);
                        var gear=plan.Items.Where(i=>i.Template.Kind!=LocalItemKind.Stackable).ToArray();
                        if(epic)Check.Equal(1,gear.Length);
                        else
                        {
                            var golden=plan.Items.Single(i=>i.Template.TemplateId==490023244);
                            Check.True(difficulty==1?golden.Count is >=9 and <=11:golden.Count is >=11 and <=13);
                            foreach(var item in gear)Check.True(pool.Contains(item.Template.TemplateId));
                        }
                        foreach(var item in gear)
                        {
                            Check.Equal(1U,item.Count);Check.True(item.Attributes.QualitySeed is >0 and <999999999);
                            Check.Equal(item.Template.MaximumDurability,item.Attributes.Durability);
                        }
                        var pending=LocalAssetMutations.PlanChange(account,assets,[],LocalDungeonSpecialRewardRules.Grants(plan),new());
                        Check.Equal(plan.Items.Length,LocalItemRules.All(pending).Length);
                        evidence.Add(new{difficulty,seed,plan.Container,Items=plan.Items.Select(i=>new{i.Template.TemplateId,i.Count}),plan.ResourceHash});
                    }
                }
                if(premiumSeen.Count<2)
                {
                    var paid=premium.Plan(run,5);
                    if(paid.Surprise)
                    {
                        LocalDungeonSettlementRules.ValidatePaidPlan(paid);Check.Equal(id,LocalDungeonSettlementRules.PremiumDungeon(paid));
                        Check.Equal(70000U,paid.Cost);var item=paid.Items.Single();
                        Check.True(item.Template.TemplateId==10312874?item.Count is 3 or 4 or 5 or 8:
                            item.Template.TemplateId==10312873&&item.Count is 2 or 3 or 4);
                        premiumSeen.Add(item.Template.TemplateId);
                    }
                }
                if(seen.Count==3&&premiumSeen.Count==2)break;
            }
            Check.Equal(3,seen.Count);Check.Equal(2,premiumSeen.Count);
        }
        File.WriteAllText(Path.Combine(Program.Work,"memory-special-resource-evidence.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}
