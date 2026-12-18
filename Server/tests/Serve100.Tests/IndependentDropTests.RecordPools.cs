using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentDropTests
{
    private static Task RecordLocalPools()
    {
        string Row(uint basis,uint replacement,uint dungeon)=>
            "0 700 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 5\n[list]\n"+basis+" 1\n[/list]\n"
            +"[replace list]\n[dungeon condition]\n1 "+dungeon+" 1 2\n"+replacement+" 1\n[/replace list]\n";
        var material=Material(6102);
        string source=Wrap(InlineRow(Inline.TemplateId+" 1")+Row(External.TemplateId,Replacement.TemplateId,901)+Row(Inline.TemplateId,material.TemplateId,902));
        var catalog=LocalIndependentDropCatalog.Parse(source,[Inline,External,Replacement,material]);
        foreach(var (dungeon,difficulty,expected) in new (uint,byte,uint[])[]{
            (901,0,[Inline.TemplateId,External.TemplateId,Inline.TemplateId]),
            (900,0,[Inline.TemplateId,External.TemplateId,Inline.TemplateId]),
            (901,4,[Inline.TemplateId,Replacement.TemplateId,Inline.TemplateId]),
            (902,4,[Inline.TemplateId,External.TemplateId,material.TemplateId]),
            (903,4,[Inline.TemplateId,External.TemplateId,Inline.TemplateId])})
        {
            var run=Run(Definition(dungeon) with {Difficulty=difficulty});
            var actual=catalog.Roll(run,402,run.Room!.Monsters[0]);
            Check.True(actual.Select(row=>row.Template!.TemplateId).SequenceEqual(expected));
            Check.True(actual.SequenceEqual(catalog.Roll(run,402,run.Room.Monsters[0])));
        }
        // A missing selected replacement cannot restore this record's base,
        // disable flag1, or switch the unrelated flag5 record to its replacement.
        var unavailable=LocalIndependentDropCatalog.Parse(source.Replace(Replacement.TemplateId+" 1\n[/replace list]","999 1\n[/replace list]",StringComparison.Ordinal),
            [Inline,External,material]);
        var challenge=Run(Definition(901) with {Difficulty=4});
        var retained=unavailable.Roll(challenge,402,challenge.Room!.Monsters[0]);
        Check.Equal(2,retained.Length);Check.True(retained.All(row=>row.Template!.TemplateId==Inline.TemplateId));
        return Task.CompletedTask;
    }
}
