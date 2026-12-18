using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalEntryHostTests
{
    private static Task ActualTpSkills()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath!);
        var catalog=new LocalSkillCatalog(resources);catalog.Prepare([0]);
        var initial=new LocalGameplayProfile(catalog.Initial(0),new(0,14670,51,0,156,156,0,100,100),LocalQuestState.Empty,true);
        var before=LocalSkillsRules.Advance(0,100,initial,1,catalog);
        // Frozen level100 branch1 allocation, expressed as semantic deltas.
        // No live character database, packet suffix or capture identity is used.
        (ushort Id,byte Levels)[] allocation=[(186,10),(27,19),(261,5),(33,9),(38,10),(105,1),(110,10),(11,1),
            (17,1),(49,1),(58,1),(7,20),(9,33),(73,28),(72,31),(68,36),(98,31),(109,36),(108,38),(107,41),
            (8,42),(16,48),(46,9),(1,5),(3,10),(20,43),(64,38),(217,5),(152,5),(260,5),(154,5),(247,5),(161,1)];
        var request=new LocalSkillTrainingRequest(0,1,allocation.Select(s=>new LocalSkillTrainingEntry(s.Id,s.Levels,false)).ToImmutableArray());
        var learned=LocalSkillsRules.Train(0,100,before,request,catalog);
        Check.Equal(33,learned.Changed.Length);Check.Equal((ushort)0,learned.Tp);
        foreach(ushort id in new ushort[]{217,152,260,154,247})
        {Check.True(catalog.Get(0,id)!.UsesTp);Check.Equal(2,catalog.Get(0,id)!.TpCost(5));}
        Check.Equal(1,catalog.Get(0,161)!.TpCost(1));
        var after=before with {Skills=learned.Skills,Progression=before.Progression with {Sp=learned.Sp,Tp=learned.Tp}};
        var reset=LocalSkillResetRules.Reset(0,100,after,0,catalog);
        Check.Equal((ushort)14670,reset.Sp);Check.Equal((ushort)51,reset.Tp);
        Check.True(reset.Skills.SequenceEqual(before.Skills.OrderBy(s=>s.Id)));
        LocalGameplayRulesTests.SkillError(18,()=>LocalSkillsRules.Train(0,100,before with {Progression=before.Progression with {Tp=50}},request,catalog));
        return Task.CompletedTask;
    }
}
