using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal static IEnumerable<(string,Func<Task>)> ClassReplacementSkillCases()
    {
        yield return("Gameplay class replacement skills refund only purchased SP and preserve shared facts across branch round trips",ClassReplacementSkillRefund);
        yield return("Gameplay class replacement skills honor explicit free grants and reject unsafe saved ranks atomically",ClassReplacementSkillRefusals);
    }
    private sealed class ReplacementSkillCatalog(bool dependent=false,bool missingTarget=false) : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)
        {
            if(job!=0 || id is not (10 or 20 or 30 or 40 or 50 or 60) || missingTarget && id==60)return null;
            var definition=new LocalSkillDefinition(id,id<40,1,0,[10],[],[],[],[],
                id==10?[10,20,30,40]:id==30?[30,40]:[50],
                id==40 && dependent?[new(30,1)]:[],id==10?(byte)1:(byte)0,"REPLACEMENT-SYNTHETIC",id<40);
            return id==30?definition with {QuestDiscount=new(400,[5,10])}:definition;
        }
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,2,0),new(40,1,102)];
        public bool SupportsBranch(byte job,byte grow)=>job==0 && grow is 1 or 2;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>growType switch
        {
            1=>[new(20,3),new(50,2)],
            2=>[new(30,1),new(60,1)],
            _=>[]
        };
    }
    private static LocalGameplayProfile ReplacementSkillProfile()=>new(
        [new(10,4,9),new(20,4,14),new(30,2,1),new(40,1,103),new(50,2,104)],
        new(123456,7,17,1,91,156,20261015,432,321),
        LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(400,1)},true)
        {ClassReplacementCount=4};
    private static Task ClassReplacementSkillRefund()
    {
        var before=ReplacementSkillProfile();var catalog=new ReplacementSkillCatalog();
        var after=LocalClassReplacementSkills.Replace(0,28,before,2,catalog);
        // Saved 7 + initial paid ranks 3/4 (30+40) + old branch paid rank 4 (50)
        // + discounted ranks 1/2 (25+30). Old branch free ranks give no refund.
        Check.Equal((ushort)182,after.Progression.Sp);
        Check.Equal(before.Progression with {Sp=182,GrowType=2},after.Progression);
        Check.Equal(before.Quests,after.Quests);Check.Equal(before.ClassReplacementCount,after.ClassReplacementCount);
        Check.True(after.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,9),new(30,1,0),new(40,1,103),new(60,1,102)}));
        Check.Equal((ushort)7,before.Progression.Sp);Check.Equal((byte)4,before.Skills.Single(s=>s.Id==10).Level);
        // Branch grants overlap skills which were previously purchased. Their new
        // free provenance must prevent a second refund on any later branch change.
        for(int i=0;i<3;i++)
        {
            var back=LocalClassReplacementSkills.Replace(0,28,after,1,catalog);
            Check.Equal((ushort)182,back.Progression.Sp);Check.Equal((ushort)17,back.Progression.Tp);
            Check.True(back.Skills.Select(s=>(s.Id,s.Level)).SequenceEqual(new (ushort,byte)[]{(10,2),(20,3),(40,1),(50,2)}));
            Check.Equal((ushort)9,back.Skills.Single(s=>s.Id==10).Slot);Check.Equal((ushort)103,back.Skills.Single(s=>s.Id==40).Slot);
            after=LocalClassReplacementSkills.Replace(0,28,back,2,catalog);
            Check.Equal((ushort)182,after.Progression.Sp);
        }
        var undiscounted=LocalClassReplacementSkills.Replace(0,28,before with {Quests=LocalQuestState.Empty},2,catalog);
        Check.Equal((ushort)197,undiscounted.Progression.Sp);
        // A target free grant can also be a prerequisite for a common free skill.
        var dependent=LocalClassReplacementSkills.Replace(0,28,before,2,new ReplacementSkillCatalog(dependent:true));
        Check.Equal((byte)1,dependent.Skills.Single(s=>s.Id==30).Level);
        return Task.CompletedTask;
    }
    private static Task ClassReplacementSkillRefusals()
    {
        var before=ReplacementSkillProfile();var catalog=new ReplacementSkillCatalog();
        foreach(byte invalidTarget in new byte[]{0,1,3,6,0x12,255})
            SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,before,invalidTarget,catalog));
        foreach(byte old in new byte[]{0,6,0x11,255})
            SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,before with {Progression=before.Progression with {GrowType=old}},2,catalog));
        SkillError(7,()=>LocalClassReplacementSkills.Replace(0,0,before,2,catalog));
        SkillError(7,()=>LocalClassReplacementSkills.Replace(16,28,before,2,catalog));
        SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,before with {Initialized=false},2,catalog));
        SkillError(18,()=>LocalClassReplacementSkills.Replace(0,28,before with {Progression=before.Progression with {Sp=ushort.MaxValue}},2,catalog));
        var unknown=before with {Skills=before.Skills.Add(new(999,1,105))};
        SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,unknown,2,catalog));
        foreach(ushort special in new ushort[]{40,50})
        {
            var unsafeRanks=before with {Skills=before.Skills.Select(s=>s.Id==special?s with {Level=(byte)(s.Level+1)}:s).ToImmutableArray()};
            SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,unsafeRanks,2,catalog));
            Check.Equal((ushort)7,unsafeRanks.Progression.Sp);
        }
        SkillError(7,()=>LocalClassReplacementSkills.Replace(0,28,before,2,new ReplacementSkillCatalog(missingTarget:true)));
        var target=LocalClassReplacementSkills.Replace(0,28,before,2,new ReplacementSkillCatalog(dependent:true));
        // Character-script free grants remain authoritative even when their
        // purchase prerequisite is not among the target branch's free grants.
        var restored=LocalClassReplacementSkills.Replace(0,28,target,1,new ReplacementSkillCatalog(dependent:true));
        Check.Equal((ushort)182,restored.Progression.Sp);
        Check.True(restored.Skills.Any(s=>s.Id==40&&s.Level==1));Check.True(restored.Skills.All(s=>s.Id!=30));
        Check.Equal((ushort)182,target.Progression.Sp);Check.Equal((byte)2,target.Progression.GrowType);
        Check.Equal((ushort)7,before.Progression.Sp);Check.Equal(6,unknown.Skills.Length);
        return Task.CompletedTask;
    }
}
