using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // Synthetic projection of the purchase/execution declarations in Priest/DoomCrush.skl.
    private const string ImplicitActiveResource="[executable states]\n`[stand]` `[attack]` `[dash]`\n[/executable states]\n"
        +"[command]\n10 38 38 54\n[/command]\n[required level]\n80\n[required level range]\n2\n"
        +"[maximum level]\n40\n[growtype maximum level]\n0 0 0 0 0 0\n"
        +"[awakening maximum level]\n0 0 0 0 30 0 0 0 0 0 30 0 0 0 0 0 30 0\n[/awakening maximum level]\n"
        +"[purchase cost]\n90\n[/purchase cost]\n";
    private sealed class ImplicitActiveCatalog(LocalSkillDefinition skill):ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==4&&id==253?skill:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private static Task ImplicitActiveSkill()
    {
        VerifyImplicitActive(LocalSkillCatalog.Parse(253,ImplicitActiveResource));
        // ATMage/ViolentStorm also omits [type] while declaring [jump] in [executable states].
        VerifyImplicitActive(LocalSkillCatalog.Parse(253,ImplicitActiveResource.Replace("`[dash]`","`[dash]` `[jump]`")));
        foreach(string invalid in new[]{ImplicitActiveResource+"[type]\n",ImplicitActiveResource+"[skill type]\n`[unknown]`\n",
            ImplicitActiveResource+"[command]\n99\n[/command]\n",ImplicitActiveResource+"[executable states]\n`[unknown]`\n[/executable states]\n",
            ImplicitActiveResource.Replace("[stand]","[unknown]"),ImplicitActiveResource.Replace("10 38 38 54",""),
            ImplicitActiveResource.Replace("[/command]",""),ImplicitActiveResource.Replace("[/executable states]","")})
            Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(253,invalid));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(253,ImplicitActiveResource+"[type]\n`[active]`\n[skill type]\n`[passive]`\n"));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(253,"[required level]\n80\n[maximum level]\n40\n[purchase cost]\n90\n"));
        Check.True(!LocalSkillCatalog.Parse(253,ImplicitActiveResource+"[type]\n`[passive]`\n").Active);
        return Task.CompletedTask;
    }
    private static void VerifyImplicitActive(LocalSkillDefinition skill)
    {
        Check.True(skill.Active&&skill.Purchasable);Check.Equal(80,skill.RequiredLevel);
        Check.Equal(11,skill.Cap(100,36));Check.Equal(13,skill.Cap(100,36,true));Check.Equal(0,skill.Cap(100,35,true));
        var catalog=new ImplicitActiveCatalog(skill);
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {GrowType=36,Sp=2000}};
        var request=new LocalSkillTrainingRequest(0,0,[new(253,13,false)]);
        var learned=LocalSkillsRules.Train(4,100,profile,request,catalog,true);
        Check.Equal((ushort)830,learned.Sp);Check.Equal((byte)13,learned.Skills.Single().Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(4,100,profile,request,catalog));
        var refunded=LocalSkillsRules.Train(4,100,profile with {Skills=learned.Skills,Progression=profile.Progression with {Sp=learned.Sp}},
            new(0,0,[new(253,13,true)]),catalog,true);
        Check.Equal((ushort)2000,refunded.Sp);Check.True(refunded.Skills.IsEmpty);
    }
    private static Task ImplicitActiveActual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalSkillCatalog(provider);catalog.Prepare([4]);
        var skill=catalog.Get(4,253);
        Check.True(skill is not null,"Actual Priest/DoomCrush was excluded from the job catalog");
        VerifyImplicitActive(skill!);return Task.CompletedTask;
    }
}
