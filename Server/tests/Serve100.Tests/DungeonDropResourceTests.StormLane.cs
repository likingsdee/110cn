using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task StormLaneRates()
    {
        var ordinary=Definition();
        var storm=ordinary with {Id=100000003,Difficulty=4,SelectableDifficulties=[4]};
        var hidden=storm with {Id=100000139};
        string ground=NativeGround.Replace("10000 10000 10000 10000 0","10000 200 0 0 0");
        var catalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground,[StackCandidate()],[ordinary,storm,hidden]);
        int ordinaryItems=0;
        foreach(var definition in new[]{ordinary,storm,hidden})
        {
            for(uint seed=0;seed<64;seed++)
            {
                var run=Run(definition,seed);var monster=definition.Start.Monsters[0];
                var rewards=catalog.Roll(run,402,monster);
                Check.True(rewards.SequenceEqual(catalog.Roll(run,402,monster)));
                bool boosted=definition.Id!=ordinary.Id;
                Check.Equal(boosted?5000U:100U,rewards.Single(row=>row.IsGold).Gold);
                if(boosted)
                {
                    var item=rewards.Single(row=>!row.IsGold);
                    Check.Equal(11U,item.Template!.TemplateId);Check.Equal(1U,item.ItemCount);
                }
                else ordinaryItems+=rewards.Count(row=>!row.IsGold);
            }
        }
        Check.True(ordinaryItems<16,"Unrelated dungeons must retain the original two-percent item channel");
        var zero=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground.Replace("10000 200 0 0 0","0 0 0 0 0"),[StackCandidate()],[storm]);
        Check.True(zero.Roll(Run(storm),402,storm.Start.Monsters[0]).IsEmpty);
        var dummy=storm.Start with {Monsters=[storm.Start.Monsters[0] with {Dummy=true}]};
        var cleanup=storm with {Start=dummy,Rooms=[dummy]};
        var cleanupCatalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,ground,[StackCandidate()],[cleanup]);
        Check.True(cleanupCatalog.Roll(Run(cleanup),402,dummy.Monsters[0]).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task StormLaneSourceRates()
    {
        var ordinary=Definition();var storm=ordinary with {Id=100000003,Difficulty=4,SelectableDifficulties=[4]};
        var candidate=Candidate();uint code=storm.Start.Monsters[0].Code;
        string primary=NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0");
        var local=LocalMonsterTemplateDropCatalog.Parse([(code,"[item]\n10 200\n[/item]\n")],[candidate.Template!]);
        var independent=LocalIndependentDropCatalog.Parse($"[independent drop]\n0 {code} 0 20000 20000 20000 20000 20000 1 1 1 1 1 0 0 -1 1\n[list]\n10 1\n[/list]\n[/independent drop]",[candidate.Template!]);
        var card=new LocalItemTemplate(10154434,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,DefinitionHash)
            {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None};
        var cards=LocalIndependentCardDropCatalog.Parse($"[independent drop]\n0 {code} 10154434 20000 20000 20000 20000 20000 1 1 1 1 1 0 0 -1 3\n[/independent drop]",[card]);
        var catalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,primary,[candidate],[ordinary,storm],monsterTemplates:local,independentDrops:independent,independentCards:cards);
        int ordinaryItems=0;
        for(uint seed=0;seed<64;seed++)
        {
            var run=Run(storm,seed);var rewards=catalog.Roll(run,402,storm.Start.Monsters[0]);
            Check.Equal(3,rewards.Length);Check.Equal(2,rewards.Count(row=>row.Template?.TemplateId==10));
            Check.Equal(1U,rewards.Single(row=>row.Template?.TemplateId==card.TemplateId).ItemCount);
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,storm.Start.Monsters[0])));
            ordinaryItems+=catalog.Roll(Run(ordinary,seed),402,ordinary.Start.Monsters[0]).Length;
        }
        Check.True(ordinaryItems<24);
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string source="[drop prob count]\n1\n[drop prob]\n1 5 10000 200 0 0 0\n[basis of rarity dicision]\n"
            +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 1\n";
        var room=storm.Start with {PassiveObjectCodes=[13099]};var definition=storm with {Start=room,Rooms=[room]};
        foreach(bool objectMode in new[]{false,true})
        {
            var secondary=LocalDungeonSecondaryDropSource.Parse([(objectMode?"etc/itemdropinfo_object.etc":"etc/itemdropinfo_monseter_extra.etc",source,DefinitionHash)]);
            var secondaryCatalog=LocalDungeonDropCatalog.Parse(FixedGoldCommon,primary,[StackCandidate()],[definition],secondary:secondary);
            for(uint seed=0;seed<32;seed++)
            {
                var run=Run(definition,seed) with {RewardLevel=5};
                var rewards=objectMode?secondaryCatalog.RollObject(run,room,13099):secondaryCatalog.Roll(run,402,room.Monsters[0]);
                Check.Equal(1,rewards.Count(row=>row.Template?.TemplateId==11));
                if(objectMode)Check.Equal(5000U,rewards.Single(row=>row.IsGold).Gold);
                else Check.True(rewards.All(row=>!row.IsGold));
            }
        }
        return Task.CompletedTask;
    }
}
