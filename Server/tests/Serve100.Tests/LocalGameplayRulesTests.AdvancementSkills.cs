using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class AdvancementSkillsCatalog : ILocalSkillCatalog
    {
        public bool SupportsBranch(byte job,byte branch)=>job==0 && branch is 1 or 2;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0 && id is >=10 and <=15
            ?new(id,id is 10 or 11,1,0,[10],[],[],[],[],[10],[],id==10?(byte)1:(byte)0,"SYNTHETIC"):null;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)
        {
            if(job!=0 || (growType&15)!=1)return [];
            var grants=ImmutableArray.CreateBuilder<LocalSkillRequirement>();
            grants.Add(new(10,1));grants.Add(new(11,1));
            for(int stage=1;stage<=growType>>4;stage++)grants.Add(new((ushort)(11+stage),1));
            return grants.ToImmutable();
        }
    }
    internal static Task AdvancementSkills()
    {
        const string resource="[type]\n`[active]`\n[required level]\n10\n[required level range]\n2\n[maximum level]\n20\n[growtype maximum level]\n0 2 0 0 0 0\n[purchase cost]\n10\n";
        const string awakening="[awakening maximum level]\n0 4 0 0 0 0 0 7 0 0 0 0 0 9 0 0 0 0\n[/awakening maximum level]\n";
        var definition=LocalSkillCatalog.Parse(11,resource+awakening);
        Check.Equal(2,definition.Cap(100,1));Check.Equal(4,definition.Cap(100,0x11));
        Check.Equal(7,definition.Cap(100,0x21));Check.Equal(9,definition.Cap(100,0x31));
        Check.Equal(0,definition.Cap(100,0x12));Check.Equal(0,definition.Cap(100,0x10));
        Check.Equal(0,definition.Cap(9,0x31));Check.Equal(1,definition.Cap(10,0x31));Check.Equal(2,definition.Cap(12,0x31));
        var primary=LocalSkillCatalog.Parse(11,resource+awakening.Replace("0 4 0 0 0 0","0 0 0 0 0 0"));
        Check.Equal(2,primary.Cap(100,0x11));
        var legacy=LocalSkillCatalog.Parse(11,resource+"[second growtype maximum level]\n0 0 4 7 0 0 0 0 0 0 0 0\n");
        Check.Equal(4,legacy.Cap(100,0x11));Check.Equal(7,legacy.Cap(100,0x21));Check.Equal(2,legacy.Cap(100,0x31));
        foreach(string invalid in new[]{"[awakening maximum level]\n1\n","[awakening maximum level]\n-1 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0\n",
            "[second growtype maximum level]\n0 1\n",awakening+"[second growtype maximum level]\n0 0 5 7 0 0 0 0 0 0 0 0\n"})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(11,resource+invalid));
        var redundant=LocalSkillCatalog.Parse(11,resource+awakening+"[second growtype maximum level]\n0 0 4 7 0 0 0 0 0 0 0 0\n");
        Check.Equal(9,redundant.Cap(100,0x31));
        var repeatedFitness=LocalSkillCatalog.Parse(11,resource+awakening+"[skill fitness growtype]\n[/skill fitness growtype]\n[skill fitness growtype]\n1\n[/skill fitness growtype]\n");
        Check.True(repeatedFitness.Fitness.SequenceEqual(new[]{1}));
        var discounted=LocalSkillCatalog.Parse(60,resource.Replace("[purchase cost]\n10","[purchase cost]\n45 60")
            .Replace("0 2 0 0 0 0","0 10 0 0 0 0")+"[sp discount quest]\n100 10 15\n[/sp discount quest]\n",1);
        var cleared=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(100,1)};
        Check.Equal(45,discounted.Cost(1,LocalQuestState.Empty));Check.Equal(35,discounted.Cost(1,cleared));
        Check.Equal(45,discounted.Cost(3,cleared));
        var repeatedDiscount=LocalSkillCatalog.Parse(60,resource+"[sp discount quest]\n100 10\n[/sp discount quest]\n[sp discount quest]\n100 10\n[/sp discount quest]\n");
        Check.Equal(0,repeatedDiscount.Cost(1,cleared));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(60,resource+"[sp discount quest]\n100 10\n[/sp discount quest]\n[sp discount quest]\n100 11\n[/sp discount quest]\n"));
        foreach(string invalid in new[]{"100","0 10","30000 10","100 -1"})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(60,resource+"[sp discount quest]\n"+invalid+"\n[/sp discount quest]\n"));
        var temporary=LocalSkillCatalog.Parse(61,resource.Replace("0 2 0 0 0 0","0 0 0 0 0 0").Replace("[purchase cost]\n10","[purchase cost]\n20")
            +"[awakening maximum level]\n0 0 0 0 0 0 0 3 0 0 0 0 0 0 0 0 0 0\n[/awakening maximum level]\n");
        var effectCatalog=new DefinitionSkillsCatalog(discounted,temporary);
        var paid=Profile(100) with {Skills=[new(60,3,1),new(61,3,2)],Progression=Profile(100).Progression with {GrowType=0x21}};
        var afterQuest=paid with {Quests=cleared,Progression=paid.Progression with {GrowType=0x31,Sp=110}};
        ImmutableArray<LocalSkillQuestEffect> effects=[new(0,60,true,false),new(0,61,false,true),new(1,999,true,false)];
        var settled=LocalSkillsRules.ApplyQuestEffects(0,100,paid,afterQuest,effects,effectCatalog);
        Check.Equal((ushort)200,settled.Progression.Sp);Check.Equal(new LocalLearnedSkill(60,3,1),settled.Skills.Single());
        Check.Equal((ushort)200,LocalSkillsRules.ApplyQuestEffects(0,100,settled,settled,effects,effectCatalog).Progression.Sp);
        Check.Equal((ushort)100,paid.Progression.Sp);Check.Equal(2,paid.Skills.Length);
        SkillError(18,()=>LocalSkillsRules.ApplyQuestEffects(0,100,paid,afterQuest with {Progression=afterQuest.Progression with {Sp=ushort.MaxValue}},effects,effectCatalog));
        var trainedDiscount=LocalSkillsRules.Train(0,100,settled,new(0,0,[new(60,1,false)]),effectCatalog);
        Check.Equal((ushort)155,trainedDiscount.Sp);
        var refundDiscount=LocalSkillsRules.Train(0,100,settled with {Skills=trainedDiscount.Skills,Progression=settled.Progression with {Sp=trainedDiscount.Sp}},new(0,0,[new(60,1,true)]),effectCatalog);
        Check.Equal((ushort)200,refundDiscount.Sp);
        var finalGate=LocalSkillCatalog.Parse(70,resource+"[enable by third awakening quest]\n2 1\n[/enable by third awakening quest]\n");
        var duplicateFinalGate=LocalSkillCatalog.Parse(292,resource+"[enable by third awakening quest]\n2 1\n[/enable by third awakening quest]\n[enable by third awakening quest]\n2 1\n[/enable by third awakening quest]\n");
        Check.Equal(finalGate.ThirdAwakeningRequirements.Count,duplicateFinalGate.ThirdAwakeningRequirements.Count);
        Check.True(duplicateFinalGate.ThirdAwakeningRequirements[2]);
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(292,resource+"[enable by third awakening quest]\n2 1\n[/enable by third awakening quest]\n[enable by third awakening quest]\n2 0\n[/enable by third awakening quest]\n"));
        var closedCostResource=resource.Replace("[purchase cost]\n10\n","[purchase cost]\n10\n[/purchase cost]\n");
        var duplicateCost=LocalSkillCatalog.Parse(146,closedCostResource+"[purchase cost]\n10\n[/purchase cost]\n");
        Check.Equal(10,duplicateCost.Cost(1));
        var overriddenCost110=LocalSkillCatalog.Parse(49,closedCostResource+"[purchase cost]\n40\n[/purchase cost]\n",isClient110:true);
        Check.Equal(40,overriddenCost110.Cost(1));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(49,closedCostResource+"[purchase cost]\n40\n[/purchase cost]\n",isClient110:false));
        var duplicateType=LocalSkillCatalog.Parse(109,resource+"[type]\n`[active]`\n");
        Check.True(duplicateType.Active);
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(109,resource+"[type]\n`[passive]`\n"));
        var beforeGate=LocalSkillCatalog.Parse(71,resource+"[enable by third awakening quest]\n2 0\n[/enable by third awakening quest]\n");
        var upperGate=LocalSkillCatalog.Parse(72,resource+"[enable by third awakening quest]\n1 1 2 0\n[/enable by third awakening quest]\n");
        Check.True(finalGate.OrdinarySp && beforeGate.OrdinarySp && upperGate.OrdinarySp);
        foreach(string invalid in new[]{"1 1","1 0 2 0","1 1 2 1","3 1","2 1 2 0"})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(70,resource+"[enable by third awakening quest]\n"+invalid+"\n[/enable by third awakening quest]\n"));
        var gatedCatalog=new DefinitionSkillsCatalog(finalGate,beforeGate,upperGate);
        var secondStage=Profile() with {Skills=[],Progression=Profile().Progression with {GrowType=0x21}};
        SkillError(217,()=>LocalSkillsRules.Train(0,100,secondStage,new(0,0,[new(70,1,false)]),gatedCatalog));
        SkillError(217,()=>LocalSkillsRules.Train(0,100,secondStage,new(0,0,[new(72,1,false)]),gatedCatalog));
        var upperStage=secondStage with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6413,1)}};
        Check.Equal((ushort)90,LocalSkillsRules.Train(0,100,upperStage,new(0,0,[new(72,1,false)]),gatedCatalog).Sp);
        var temporaryPurchase=LocalSkillsRules.Train(0,100,secondStage,new(0,0,[new(71,1,false)]),gatedCatalog);
        var finalStage=secondStage with {Skills=temporaryPurchase.Skills,Progression=secondStage.Progression with {GrowType=0x31,Sp=90}};
        Check.Equal((ushort)80,LocalSkillsRules.Train(0,100,finalStage,new(0,0,[new(70,1,false)]),gatedCatalog).Sp);
        SkillError(217,()=>LocalSkillsRules.Train(0,100,finalStage,new(0,0,[new(71,1,false)]),gatedCatalog));
        Check.Equal((ushort)100,LocalSkillsRules.Train(0,100,finalStage,new(0,0,[new(71,1,true)]),gatedCatalog).Sp);
        var gateRefund=LocalSkillsRules.ApplyQuestEffects(0,100,finalStage,finalStage,[new(0,71,false,true)],gatedCatalog);
        Check.Equal((ushort)100,gateRefund.Progression.Sp);Check.True(gateRefund.Skills.IsEmpty);

        const string character="[initial value]\n[skill]\n10 1 1\n[/skill]\n[growtype 1]\n[HP MAX]\n10\n[growtype 2]\n[skill]\n11 1 1 15 2 15\n[/skill]\n[awakening 1]\n[awakening skill]\n12 1\n[/awakening skill]\n[pvp awakening skill]\n99 1\n[/pvp awakening skill]\n[awakening 2]\n[awakening skill]\n13 1\n[/awakening skill]\n[awakening 3]\n[awakening skill]\n14 1\n[/awakening skill]\n[growtype 3]\n[skill]\n15 1 5\n[/skill]\n";
        var parsed=LocalSkillCatalog.ParseAdvancementGrants(character);
        Check.Equal(3,parsed.Count);Check.True(parsed[0].IsEmpty);Check.Equal(5,parsed[1].Length);Check.Equal(1,parsed[2].Length);
        Check.Equal(new LocalAdvancementSkillGrant(15,2,15,0),parsed[1][1]);
        Check.Equal(new LocalAdvancementSkillGrant(14,1,1,3),parsed[1][4]);
        Check.True(!parsed.Values.SelectMany(v=>v).Any(g=>g.Id is 10 or 99));
        Check.True(!LocalSkillCatalog.ParseAdvancementGrants(character.Replace("11 1 1 15 2 15","11 0 1 15 2 15"))[1].Any(g=>g.Id==11));
        foreach(string invalid in new[]{character.Replace("15 2 15","15 2"),character.Replace("12 1\n[/awakening skill]","12\n[/awakening skill]"),
            character.Replace("15 2 15","15 2 0"),character.Replace("[growtype 3]","[growtype 2]"),character.Replace("[awakening 3]","[awakening 2]")})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.ParseAdvancementGrants(invalid));

        var catalog=new AdvancementSkillsCatalog();var before=Profile(100) with {Skills=[new(10,3,7),new(15,2,102)],Progression=Profile(100).Progression with {Tp=9}};
        var first=LocalSkillsRules.Advance(0,50,before,1,catalog);
        Check.Equal((byte)1,first.Progression.GrowType);Check.Equal((ushort)100,first.Progression.Sp);Check.Equal((ushort)9,first.Progression.Tp);
        Check.Equal(new LocalLearnedSkill(10,3,7),first.Skills.Single(s=>s.Id==10));Check.Equal(new LocalLearnedSkill(15,2,102),first.Skills.Single(s=>s.Id==15));
        Check.Equal(new LocalLearnedSkill(11,1,0),first.Skills.Single(s=>s.Id==11));
        var final=LocalSkillsRules.Advance(0,100,first,0x31,catalog);
        Check.Equal(6,final.Skills.Length);Check.Equal((ushort)103,final.Skills.Single(s=>s.Id==12).Slot);
        Check.True(final.Skills.SequenceEqual(LocalSkillsRules.Advance(0,100,final,0x31,catalog).Skills));
        Check.True(before.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,3,7),new(15,2,102)}));
        SkillError(18,()=>LocalSkillsRules.Train(0,100,final,new(0,0,[new(12,1,true)]),catalog));
        var purchase=LocalSkillsRules.Train(0,100,final,new(0,0,[new(12,2,false)]),catalog);
        var refund=LocalSkillsRules.Train(0,100,final with {Skills=purchase.Skills,Progression=final.Progression with {Sp=purchase.Sp}},new(0,0,[new(12,2,true)]),catalog);
        Check.Equal((ushort)100,refund.Sp);Check.Equal((byte)1,refund.Skills.Single(s=>s.Id==12).Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Advance(0,100,before with {Initialized=false},1,catalog));
        var full=before with {Skills=Enumerable.Range(102,153).Select(i=>new LocalLearnedSkill((ushort)(i+1000),1,(ushort)i)).ToImmutableArray()};
        SkillError(7,()=>LocalSkillsRules.Advance(0,100,full,0x11,catalog));
        return Task.CompletedTask;
    }
    internal static void ActualAdvancementSkills(PvfResourceProvider resources,LocalSkillCatalog catalog)
    {
        catalog.Prepare(Enumerable.Range(0,16).Select(i=>(byte)i));
        byte[] branches=[5,4,4,5,4,4,4,4,5,0,0,5,4,4,4,4];
        for(byte job=0;job<16;job++)
        {
            var initial=catalog.Initial(job);LocalSkillsRules.Validate(initial);
            for(byte branch=1;branch<=5;branch++)Check.Equal(branch<=branches[job],catalog.SupportsBranch(job,branch));
            for(byte branch=0;branch<=branches[job];branch++)
            {
                var profile=Profile(1234) with {Skills=initial};
                for(byte stage=0;stage<=3;stage++)
                {
                    byte grow=(byte)(branch+(stage<<4));
                    profile=LocalSkillsRules.Advance(job,100,profile,grow,catalog);
                    Check.Equal((ushort)1234,profile.Progression.Sp);
                    foreach(var grant in catalog.AdvancementGrants(job,100,grow))
                        Check.True(profile.Skills.Any(s=>s.Id==grant.Id && s.Level>=grant.Level),$"Missing actual grant {job}/{grow}/{grant.Id}");
                    Check.True(profile.Skills.SequenceEqual(LocalSkillsRules.Advance(job,100,profile,grow,catalog).Skills));
                }
            }
        }
        var sword=catalog.AdvancementGrants(0,100,0x31);
        foreach(ushort id in new ushort[]{86,91,239,112})Check.True(sword.Any(g=>g.Id==id && g.Level==1));
        Check.True(!catalog.AdvancementGrants(0,1,1).Any(g=>g.Id is 25 or 65 or 8));
        Check.True(catalog.AdvancementGrants(0,5,1).Any(g=>g.Id==25));
        Check.True(catalog.AdvancementGrants(0,10,1).Any(g=>g.Id==65));
        Check.True(catalog.AdvancementGrants(0,15,1).Any(g=>g.Id==8));
        var first=catalog.Get(0,91)!;var second=catalog.Get(0,239)!;
        var upper=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(6413,1)};
        Check.Equal(45,first.Cost(2));Check.Equal(30,first.Cost(2,upper));
        Check.Equal(80,second.Cost(2));Check.Equal(45,second.Cost(2,upper));
        foreach(ushort id in new ushort[]{319,324,329})
        {
            var skill=catalog.Get(0,id)!;Check.True(skill.Cap(100,0x21)>0);Check.Equal(0,skill.Cap(100,0x31));
        }
        Check.True(catalog.Get(0,112)!.Cap(100,0x31)>0);Check.Equal(0,catalog.Get(0,112)!.Cap(100,0x21));
        Check.True(catalog.Get(0,324)!.ThirdAwakeningRequirements[1]);
        Check.True(!catalog.Get(0,324)!.ThirdAwakeningRequirements[2]);
    }
}
