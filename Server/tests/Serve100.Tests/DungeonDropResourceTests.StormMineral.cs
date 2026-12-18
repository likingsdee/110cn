using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    internal static LocalDungeonDropCatalog StormMaterialCatalog(LocalDungeonDefinition definition)
        =>LocalDungeonDropCatalog.Parse(FixedGoldCommon,NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0"),
            [StackCandidate(10312876)],[definition]);
    private static Task StormMineral()
    {
        var ordinary=Definition(type:3);var storm=ordinary with {Id=100000003,Difficulty=4,SelectableDifficulties=[4]};
        var hidden=storm with {Id=100000139};var story=ordinary with {Id=100000196};
        foreach(var definition in new[]{ordinary,storm,hidden,story})
        {
            var catalog=StormMaterialCatalog(definition);var boss=definition.Start.Monsters[0];
            for(uint seed=0;seed<32;seed++)
            {
                var run=Run(definition,seed);var drops=catalog.Roll(run,402,boss);
                if(!LocalStormLaneRules.Supported(definition.Id))Check.True(drops.IsEmpty);
                else
                {
                    Check.Equal(1,drops.Length);Check.Equal(10312876U,drops[0].Template!.TemplateId);Check.Equal(1U,drops[0].ItemCount);
                    Check.True(drops.SequenceEqual(catalog.Roll(run,402,boss)));
                    Check.Equal(1,LocalDungeonDropRules.Freeze(run,run.Room!,402,1,drops).Length);
                }
            }
        }
        foreach(uint id in new uint[]{100000003,100000139})
        {
            var monster=storm.Start.Monsters[0] with {Type=0};var room=storm.Start with {Monsters=[monster]};
            var definition=storm with {Id=id,Start=room,Rooms=[room]};var catalog=StormMaterialCatalog(definition);int hits=0;
            for(uint seed=0;seed<512;seed++)
            {
                var run=Run(definition,seed);var drops=catalog.Roll(run,402,monster);hits+=drops.Length;
                Check.True(drops.Length<=1&&drops.All(drop=>drop.Template?.TemplateId==10312876&&drop.ItemCount==1));
                Check.True(drops.SequenceEqual(catalog.Roll(run,402,monster)));
            }
            Check.True(hits is >180 and <340,"Ordinary Iolite chance must be 1% times50, not zero or a guaranteed drop");
        }
        foreach(var monster in new[]{storm.Start.Monsters[0] with {Dummy=true},storm.Start.Monsters[0] with {BlocksRoom=false}})
        {
            var room=storm.Start with {Monsters=[monster]};var definition=storm with {Start=room,Rooms=[room]};
            Check.True(StormMaterialCatalog(definition).Roll(Run(definition),402,monster).IsEmpty);
        }
        var disabled=storm with {DisableDrops=true};Check.True(StormMaterialCatalog(disabled).Roll(Run(disabled),402,disabled.Start.Monsters[0]).IsEmpty);
        var template=StackCandidate(10312876).Template!;
        Check.Throws<InvalidDataException>(()=>LocalStormLaneMaterialDropCatalog.Parse(template with {PvfGiftItem=true},[storm]));
        return Task.CompletedTask;
    }
}
