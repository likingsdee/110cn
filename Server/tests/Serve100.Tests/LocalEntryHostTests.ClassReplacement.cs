using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalEntryHostTests
{
    private static Task ClassReplacementResources()
    {
        using var configuration=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var jobs=Enumerable.Range(0,16).Select(n=>(byte)n).ToArray();
        var progression=new LocalProgressionCatalog(resources);Check.Equal(16,progression.Prepare(jobs));
        var policy=progression.ClassReplacementPolicy!;
        Check.Equal((byte)1,policy.MinimumLevel);Check.Equal((byte)69,policy.MaximumLevel);
        Check.True(policy.Gold.SequenceEqual(new uint[]{0,100113,133484,177979,237305,316406,421875,562500,750000,1000000}));
        Check.Equal(0U,policy.Cost(28,0));Check.Equal(100113U,policy.Cost(28,1));Check.Equal(1000000U,policy.Cost(69,126));
        Check.Throws<InvalidDataException>(()=>policy.Cost(70,0));
        var skills=new LocalSkillCatalog(resources);Check.True(skills.Prepare(jobs)>3000);
        int transitions=0;
        foreach(byte job in jobs.Where(j=>j is not (9 or 10)))
        foreach(byte level in new byte[]{28,69})
        foreach(byte source in Enumerable.Range(1,5).Select(n=>(byte)n).Where(g=>skills.SupportsBranch(job,g)))
        {
            var initial=new LocalGameplayProfile(skills.Initial(job),LocalProgressionState.Empty with {Sp=123,Tp=4},LocalQuestState.Empty,true);
            var before=LocalSkillsRules.Advance(job,level,initial,source,skills);
            foreach(byte target in Enumerable.Range(1,5).Select(n=>(byte)n).Where(g=>g!=source&&skills.SupportsBranch(job,g)))
            {
                var after=LocalClassReplacementSkills.Replace(job,level,before,target,skills);
                var restored=LocalClassReplacementSkills.Replace(job,level,after,source,skills);
                Check.Equal((ushort)123,after.Progression.Sp);Check.Equal((ushort)123,restored.Progression.Sp);
                Check.Equal((ushort)4,restored.Progression.Tp);
                Check.True(before.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)
                    .SequenceEqual(restored.Skills.Select(s=>(s.Id,s.Level)).OrderBy(s=>s.Id)));
                transitions++;
            }
        }
        Check.True(transitions>200);return Task.CompletedTask;
    }
}
