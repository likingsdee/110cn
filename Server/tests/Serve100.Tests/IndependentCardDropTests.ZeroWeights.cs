using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentCardDropTests
{
    private static Task ZeroWeightLists()
    {
        string List(string body)=>Wrap(Row(4,"1000000 1000000 1000000 1000000 1000000","1 1 1 1 1")
            .Replace($"{Card.TemplateId} 1",body,StringComparison.Ordinal));
        var run=Run(100,4);
        var empty=LocalIndependentCardDropCatalog.Parse(List("999 0"),[]);
        Check.Equal(1,empty.EntryCount);Check.Equal(0,empty.TemplateCount);
        Check.True(empty.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
        var mixed=LocalIndependentCardDropCatalog.Parse(List($"999 0 {Card.TemplateId} 3 998 0"),[Card]);
        Check.Equal(1,mixed.TemplateCount);
        for(uint seed=0;seed<64;seed++)
        {
            var reward=mixed.Roll(run with {Seed=seed},402,run.Room!.Monsters[0]).Single();
            Check.Equal(Card.TemplateId,reward.Template!.TemplateId);Check.Equal(1U,reward.ItemCount);
        }
        // Zero-weight declarations remain part of source identity.
        var changed=LocalIndependentCardDropCatalog.Parse(List($"997 0 {Card.TemplateId} 3 998 0"),[Card]);
        Check.True(changed.Hash!=mixed.Hash);
        // Optional already-prepared zero-weight templates remain valid but do not become rewards.
        Check.True(LocalIndependentCardDropCatalog.Parse(List($"{Card.TemplateId} 0"),[Card])
            .Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalIndependentCardDropCatalog.Parse(List($"{Card.TemplateId} -1"),[Card]));
        return Task.CompletedTask;
    }
}
