using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class IndependentDropTests
{
    private static Task InitialDurability()
    {
        var material=Material(6001);
        const string direct="0 700 100140510 1000000 1000000 1000000 1000000 1000000 3 3 3 3 3 0 0 -1 0\n";
        const string list="0 700 0 500000 500000 500000 500000 500000 7 7 7 7 3 0 0 -1 1\n[list]\n100140512 1 6001 1 999 1\n[/list]\n";
        const string external="0 700 100140511 100000000 100000000 100000000 100000000 100000000 2 2 2 2 2 0 0 -1 2\n";
        var catalog=LocalIndependentDropCatalog.Parse(Wrap(direct+external+list),[Inline,External,Replacement,material]);
        var generation=LocalDungeonEquipmentGenerationParameters.Parse("[damaged equipment ratio]\n50",new('F',64));
        bool listVaries=false,directDamaged=false,materialSeen=false,missingSeen=false;
        for(uint seed=0;seed<96;seed++)
        {
            var run=Run(Definition(900)) with {Seed=seed};var monster=run.Room!.Monsters[0];
            var before=catalog.Roll(run,402,monster);var after=catalog.Roll(run,402,monster,generation);
            Check.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(after.Select(row=>row with {Durability=row.Template!.MaximumDurability})));
            var copied=after.Where(row=>row.Template!.TemplateId==External.TemplateId).ToArray();
            Check.Equal(3,copied.Length);Check.Equal(1,copied.Select(row=>row.Durability).Distinct().Count());
            Check.Equal(1,copied.Select(row=>row.QualitySeed).Distinct().Count());
            var externalCopies=after.Where(row=>row.Template!.TemplateId==Replacement.TemplateId).ToArray();
            Check.Equal(2,externalCopies.Length);Check.Equal(1,externalCopies.Distinct().Count());
            directDamaged|=copied[0].Durability<28;
            var individuallyCreated=after.Where(row=>row.Template!.TemplateId==Inline.TemplateId).ToArray();
            listVaries|=individuallyCreated.Select(row=>row.Durability).Distinct().Count()>1;
            materialSeen|=after.Any(row=>row.Template!.TemplateId==6001);
            missingSeen|=after.Length<8;
            foreach(var reward in after)
            {
                LocalDungeonDropRules.ValidateReward(reward);
                if(reward.Template!.Kind!=LocalItemKind.Stackable)Check.True(reward.Durability is >=14 and <=28);
            }
            Check.Equal(JsonSerializer.Serialize(after),JsonSerializer.Serialize(catalog.Roll(run,402,monster,generation)));
        }
        Check.True(listVaries&&directDamaged&&materialSeen&&missingSeen);
        return Task.CompletedTask;
    }
}
