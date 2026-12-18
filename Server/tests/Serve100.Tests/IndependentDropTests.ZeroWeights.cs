using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentDropTests
{
    private static Task ZeroWeightLists()
    {
        var run=RunAt(100,4);
        foreach(string pool in new[]{"999 0",$"{Inline.TemplateId} 0 999 0"})
        {
            var empty=LocalIndependentDropCatalog.Parse(Wrap(InlineRow(pool)),[]);
            Check.Equal(1,empty.RecordCount);Check.True(empty.HasSupportedEntries(700));
            for(uint seed=0;seed<8;seed++)
                Check.True(empty.Roll(run with {Seed=seed},402,run.Room!.Monsters[0]).IsEmpty);
        }
        string mixed=$"{Inline.TemplateId} 1 999 0 {Replacement.TemplateId} 3";
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(InlineRow(mixed)),[Inline,Replacement]);
        bool first=false,second=false;
        for(uint seed=0;seed<64;seed++)
        {
            var sampled=run with {Seed=seed};
            uint expected=Choice(sampled,catalog.Hash,1,4)==0?Inline.TemplateId:Replacement.TemplateId;
            var reward=catalog.Roll(sampled,402,sampled.Room!.Monsters[0]).Single();
            Check.Equal(expected,reward.Template!.TemplateId);first|=expected==Inline.TemplateId;second|=expected==Replacement.TemplateId;
        }
        Check.True(first&&second);
        string replacement=$"0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 5\n"
            +$"[list]\n{Inline.TemplateId} 1\n[/list]\n[replace list]\n[dungeon condition]\n1 901 1 2\n999 0\n[/replace list]\n";
        var replaced=LocalIndependentDropCatalog.Parse(Wrap(InlineRow($"{Inline.TemplateId} 1")+replacement),[Inline]);
        Check.Equal(Inline.TemplateId,replaced.Roll(run,402,run.Room!.Monsters[0]).Single().Template!.TemplateId);
        var normal=RunAt(100,0);
        var ordinary=replaced.Roll(normal,402,normal.Room!.Monsters[0]);
        Check.Equal(2,ordinary.Length);Check.True(ordinary.All(row=>row.Template!.TemplateId==Inline.TemplateId));
        return Task.CompletedTask;
    }

    private static Task ZeroWeightPreparation()
    {
        byte[] Bytes(string text)=>System.Text.Encoding.ASCII.GetBytes(text);
        string path=ResourceCacheTests.Write("independent-zero-weight-template",
            ("etc/independent_drop.etc",Bytes(Wrap(InlineRow("999 0"))),0),
            ("etc/independent_drop_card.etc",Bytes("[independent drop]\n0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 4\n[list]\n999 0\n[/list]\n[/independent drop]"),0),
            ("list/equipment.lst",Bytes("120 `equipment/not-loaded.equ`"),0),
            ("list/stackable.lst",Bytes("999 `stackable/not-loaded.stk`"),0));
        using var resources=new PvfResourceProvider(path);var items=new LocalPvfItemTemplates(resources);
        var independent=LocalIndependentDropCatalog.Prepare(resources,items);
        var cards=LocalIndependentCardDropCatalog.Prepare(resources,items);
        Check.Equal(1,independent.RecordCount);Check.Equal(0,independent.TemplateCount);
        Check.Equal(1,cards.EntryCount);Check.Equal(0,cards.TemplateCount);Check.True(items.Get(999) is null);
        var run=RunAt(100,4);
        Check.True(independent.Roll(run,402,run.Room!.Monsters[0]).IsEmpty);
        Check.True(cards.Roll(run,402,run.Room.Monsters[0]).IsEmpty);
        return Task.CompletedTask;
    }
}
