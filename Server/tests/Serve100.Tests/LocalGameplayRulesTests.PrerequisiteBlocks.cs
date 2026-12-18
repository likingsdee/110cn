using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // Semantic fields from job6 SacrificialPact.skl: an empty prerequisite
    // placeholder precedes its real two-pair declaration. This is a synthetic
    // reduced resource vector; no missing C29 request body is inferred from it.
    private const string PactSkillText="""
        [purchase cost]
        30
        [/purchase cost]
        [required level]
        40
        [required level range]
        3
        [pre required skill]
        [/pre required skill]
        [type]
        `[passive]`
        [maximum level]
        10
        [growtype maximum level]
        0 0 1 0 0 0
        [skill fitness growtype]
        2
        [/skill fitness growtype]
        [pre required skill]
        50 1 37 1
        [/pre required skill]
        """;
    private sealed class PactSkillsCatalog(LocalSkillDefinition pact):ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=6?null:id switch
        {
            122=>pact,
            37 or 50=>new(id,true,1,0,[5],[],[],[],[],[10],[],0,"SYNTHETIC"),
            _=>null
        };
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private static Task RepeatedSkillPrerequisites()
    {
        var definition=LocalSkillCatalog.Parse(122,PactSkillText);
        Check.True(definition.Prerequisites.SequenceEqual(new LocalSkillRequirement[]{new(50,1),new(37,1)}));
        var repeated=LocalSkillCatalog.Parse(122,PactSkillText+"\n[pre required skill]\n50 1 37 1\n[/pre required skill]\n");
        Check.True(repeated.Prerequisites.SequenceEqual(definition.Prerequisites));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(122,PactSkillText
            +"\n[pre required skill]\n50\n[/pre required skill]\n[pre required skill]\n1\n[/pre required skill]\n"));
        Check.Equal(1,definition.Cap(100,0x32));Check.Equal(0,definition.Cap(100,0x31));Check.Equal(30,definition.Cost(1));
        var catalog=new PactSkillsCatalog(definition);
        var before=Profile(100) with {Skills=[new(37,1,0),new(50,1,1)],
            Progression=Profile(100).Progression with {GrowType=0x32}};
        foreach(byte mode in new byte[]{0,1})
        {
            var learned=LocalSkillsRules.Train(6,100,before,new(0,mode,[new(122,1,false)]),catalog);
            Check.Equal((ushort)70,learned.Sp);Check.Equal((byte)1,learned.Skills.Single(skill=>skill.Id==122).Level);
            var after=before with {Skills=learned.Skills,Progression=before.Progression with {Sp=learned.Sp}};
            foreach(ushort prerequisite in new ushort[]{37,50})
            {
                var missing=before with {Skills=before.Skills.Where(skill=>skill.Id!=prerequisite).ToImmutableArray()};
                SkillError(19,()=>LocalSkillsRules.Train(6,100,missing,new(0,mode,[new(122,1,false)]),catalog));
                SkillError(19,()=>LocalSkillsRules.Train(6,100,after,new(0,mode,[new(prerequisite,1,true)]),catalog));
            }
            var refunded=LocalSkillsRules.Train(6,100,after,new(0,mode,[new(122,1,true)]),catalog);
            Check.Equal((ushort)100,refunded.Sp);Check.True(refunded.Skills.SequenceEqual(before.Skills));
        }
        SkillError(21,()=>LocalSkillsRules.Train(5,100,before,new(0,0,[new(122,1,false)]),catalog));
        var otherBranch=before with {Progression=before.Progression with {GrowType=0x31}};
        SkillError(217,()=>LocalSkillsRules.Train(6,100,otherBranch,new(0,0,[new(122,1,false)]),catalog));
        Check.Equal((ushort)100,before.Progression.Sp);Check.Equal(2,before.Skills.Length);
        foreach(string extra in new[]{"50 2 37 1","50 1 37","0 1"})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(122,PactSkillText+"\n[pre required skill]\n"+extra+"\n[/pre required skill]\n"));
        return Task.CompletedTask;
    }
}
