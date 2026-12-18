using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static async Task GhentSpecialSource()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var dungeons=new LocalDungeonCatalog(resources,quests);var definitions=dungeons.PreparedDefinitions();
        // Real PVF eligibility for the zero-reward ordinary-room backport.
        // The report is an independent synthetic vector, not captured gameplay.
        var unownedBody=new byte[74];unownedBody[0]=146;unownedBody[1]=1;unownedBody[4]=255;unownedBody[5]=255;
        var unowned=new LocalDungeonDeathCommand(402,ushort.MaxValue,unownedBody.ToImmutableArray());
        var ghentDefinitions=definitions.Where(row=>row.Id==100000002).ToArray();Check.Equal(4,ghentDefinitions.Length);
        foreach(var definition in ghentDefinitions)
        {
            var run=new LocalDungeonState(Guid.Empty,1,1,LocalDungeonPhase.Ready,183,[100000002],definition);
            int ordinary=0;
            foreach(var room in definition.Rooms)
            foreach(var monster in room.Monsters.Where(row=>row.Type<3&&!row.Dummy&&row.AiScriptIndex is null))
            {
                bool bossRoom=room.X==definition.BossX&&room.Y==definition.BossY;
                Check.Equal(!bossRoom,!bossRoom&&LocalDungeonCombatRules.IsUnattributedDeath(unowned,monster)
                    &&LocalDungeonCombatRules.UnattributedParticipantsInRoom(run,room,unowned));
                if(!bossRoom)ordinary++;
            }
            Check.True(ordinary>0);
        }
        var items=new LocalPvfItemTemplates(resources);var special=new LocalGhentSpecialRewardCatalog(resources,items);
        FarmingBossDropTests.ActualResources(resources,items,definitions);
        Check.True(special.Prepare(definitions)>60);Check.Equal((byte)6,special.GhentDailyLimit);
        Check.True(special.Weights(0).SequenceEqual(new[]{(10313357U,85195U),(10313337U,14805U)}));
        Check.True(special.Weights(1).SequenceEqual(new[]{(10313362U,8191U),(10313348U,1809U)}));
        var pool=special.SmartPool(0,1);Check.Equal(12,pool.Length);Check.True(pool.Contains(101040583));
        Check.True(!pool.Contains(101000856));
        var equipmentIndex=resources.ReadCommerceIndex("equipment");
        foreach(var (id,skill,jobs) in new (uint,ushort,byte[])[]{(102030571,34,[1,7]),(106040575,91,[3,8,10]),(109040369,83,[6])})
        {
            string path=equipmentIndex.Entries[id],text=resources.ReadText(path,1024*1024),hash=resources.Probe(path).Sha256;
            var tokens=resources.ReadWeaponRequirementTokens(path);
            var template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,true,text,hash,tokens);
            Check.True(template.WeaponQualification.Verified);
            Check.True(template.WeaponQualification.Jobs.SequenceEqual(jobs.Select(job=>new LocalWeaponJobSkill(job,skill))));
            foreach(byte job in jobs)
            {
                Check.True(!template.WeaponQualification.Allows(job,[]));
                Check.True(template.WeaponQualification.Allows(job,[new(skill,1,ushort.MaxValue)]));
                Check.True(!template.WeaponQualification.Allows(job,[new(skill,0,ushort.MaxValue)]));
            }
            int at=Enumerable.Range(0,tokens.Count).Single(index=>tokens[index].Type==3&&tokens[index].Text=="[required skill]");
            var changed=tokens.ToArray();changed[at+1]=changed[at+1] with {Value=skill+1};
            Check.Throws<InvalidDataException>(()=>LocalGhentSpecialRewardCatalog.ParseTemplate(id,true,text,hash,changed));
            Check.Throws<InvalidDataException>(()=>LocalGhentSpecialRewardCatalog.ParseTemplate(id,true,text,hash,tokens.Concat([tokens[at]]).ToArray()));
        }
        var character=GhentCharacter();character=character with {Gameplay=character.Gameplay with
            {Progression=character.Gameplay.Progression with {GrowType=33}}};
        Guid owner=Guid.Parse("11111111-1111-1111-1111-111111111111");
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var now=DateTimeOffset.Parse("2026-10-16T13:00:00Z");
        var evidence=new List<object>();
        foreach(byte difficulty in new byte[]{0,1})
        {
            var selected=dungeons.GetForCharacter(183,100000002,character,0,[],difficulty,0)!;
            bool smartSeen=false,materialSeen=false;
            for(uint seed=0;seed<128;seed++)
            {
                var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,183,[100000002],selected,seed)
                    {RunId=owner,RewardLevel=100,DungeonCleared=true,Room=selected.Start};
                var plan=special.Plan(account,assets,run,now)!;
                Check.Equal((byte)1,plan.Ordinal);Check.Equal((byte)6,plan.Limit);
                Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(special.Plan(account,assets,run,now)));
                var ordinary=plan.Items.Single(row=>row.Template.TemplateId==10313056);
                var golden=plan.Items.Single(row=>row.Template.TemplateId==490023243);
                Check.True(difficulty==0?ordinary.Count is >=21 and <=24:ordinary.Count is >=27 and <=29);
                Check.True(difficulty==0?golden.Count is >=21 and <=24:golden.Count is >=27 and <=29);
                Check.Equal(0U,ordinary.Attributes.QualitySeed);Check.Equal((ushort)0,ordinary.Attributes.Durability);
                var gear=plan.Items.Where(row=>row.Template.Kind!=LocalItemKind.Stackable).ToArray();
                if(gear.Length==0){Check.Equal(2,plan.Items.Length);materialSeen=true;}
                else
                {
                    Check.Equal(1,gear.Length);Check.Equal(3,plan.Items.Length);smartSeen=true;
                    Check.True(pool.Contains(gear[0].Template.TemplateId));Check.Equal(1U,gear[0].Count);
                    Check.True(gear[0].Attributes.QualitySeed is >0 and <999999999);
                    Check.Equal(gear[0].Template.MaximumDurability,gear[0].Attributes.Durability);
                }
                var pending=LocalAssetMutations.PlanChange(account,assets,[],LocalDungeonSpecialRewardRules.Grants(plan),new());
                Check.Equal(plan.Items.Length,LocalItemRules.All(pending).Length);
            }
            Check.True(smartSeen&&materialSeen);
            evidence.Add(new {Difficulty=difficulty,Weights=special.Weights(difficulty),SwordSoulPool=pool,DailyLimit=special.GhentDailyLimit,
                Policy=LocalDungeonSpecialRewardRules.Policy,special.Hash,ClientUI="NOT_OBSERVED"});
        }
        var premium=new LocalGhentPremiumCardRewardCatalog(resources,items,new GhentPremiumFallback());
        Check.Equal(11,premium.Prepare(definitions));Check.Equal(500U,premium.Chance);Check.Equal(50000U,premium.Cost);
        Check.True(premium.Weights.SequenceEqual(new[]{(2U,60000U),(3U,35000U),(4U,5000U)}));
        foreach(byte difficulty in new byte[]{0,1})
        {
            var selected=dungeons.GetForCharacter(183,100000002,character,0,[],difficulty,0)!;bool found=false;
            for(uint seed=0;seed<512;seed++)
            {
                var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,183,[100000002],selected,seed)
                    {RunId=owner,RewardLevel=100,DungeonCleared=true,Room=selected.Start};
                var plan=premium.Plan(run,5);if(!plan.Surprise)continue;
                found=true;Check.Equal(50000U,plan.Cost);Check.Equal(0U,plan.Gold);
                var reward=plan.Items.Single();Check.Equal(10312874U,reward.Template.TemplateId);Check.True(reward.Count is >=2 and <=4);
                LocalDungeonSettlementRules.ValidatePaidPlan(plan);
            }
            Check.True(found);
        }
        OtherFarmingSpecialSource(dungeons,special,premium);
        MemorySpecialSource(dungeons,special,premium);
        var actualGold=new LocalDungeonCardRewardCatalog(resources);actualGold.Prepare();
        await LocalDungeonSettlementTests.MemoryResourceSettlement(dungeons,special,premium,actualGold);
        foreach(uint dungeon in new uint[]{100000176,100000178,100000179})
            await LocalDungeonSettlementTests.MemoryResourceSettlement(dungeons,special,premium,actualGold,dungeon,
                dungeon==100000176?new byte[]{1,2}:new byte[]{2,3});
        evidence.Add(new{PremiumChance=premium.Chance,PremiumCost=premium.Cost,PremiumWeights=premium.Weights,PremiumHash=premium.Hash,
            ProbabilityEvidence="Matching reference's four-column premium table uses ticket0..9999; not ground creation-rate semantics",ClientUI="NOT_OBSERVED"});
        File.WriteAllText(Path.Combine(Program.Work,"ghent-special-resource-evidence.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));

    }
    private sealed class GhentPremiumFallback:ILocalDungeonPaidCardRewardCatalog
    {
        public string Hash=>new('F',64);
        public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)=>new("ResourceTestFallback",Hash,0,0,[],"ordinary-not-tested");
    }
}
