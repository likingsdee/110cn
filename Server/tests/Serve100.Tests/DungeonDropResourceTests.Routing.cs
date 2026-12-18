using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task HellCapabilityRouting()
    {
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string primary=NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0");
        string extra="[drop prob count]\n1\n[drop prob]\n1 5 0 0 10000 0 0\n[basis of rarity dicision]\n"
            +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 4\n";
        string hell="[drop prob count]\n1\n[dungeon difficulty drop prob]\n1 5 10000 10000 10000 10000 10000\n"
            +"[basis of rarity dicision]\n1 "+rarity+"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 1\n";
        var normalItem=Candidate(12,Equipment.Replace("[grade]\n5","[grade]\n8"));
        var hellItem=Candidate(13);
        var sources=LocalDungeonSecondaryDropSource.Parse([
            ("etc/itemdropinfo_monseter_extra.etc",extra,DefinitionHash),
            ("etc/itemdropinfo_monster_hell.etc",hell,new string('B',64))]);
        foreach(bool capable in new[]{false,true})
        {
            var definition=Definition() with {HellDungeon=capable};
            // Only grade9 is present in extra; hell retains a distinct grade5
            // pool. Its resource preparation must not select it for a normal run.
            var catalog=LocalDungeonDropCatalog.Parse(Common,primary,[normalItem],[definition],secondary:sources);
            Check.Equal(1,catalog.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra,5));
            Check.Equal(0,catalog.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.MonsterHell,5));
            for(uint seed=0;seed<16;seed++)
            {
                var run=Run(definition,seed);var monster=definition.Start.Monsters[0];
                var reward=catalog.Roll(run,402,monster);Check.Equal(1,reward.Length);Check.Equal(12U,reward[0].Template!.TemplateId);
                Check.True(reward.SequenceEqual(catalog.Roll(run,402,monster)));
            }
            var hellOnly=LocalDungeonDropCatalog.Parse(Common,primary,[hellItem],[definition],secondary:
                LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monster_hell.etc",hell,DefinitionHash)]));
            Check.Equal(1,hellOnly.SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind.MonsterHell,5));
            Check.True(hellOnly.Roll(Run(definition),402,definition.Start.Monsters[0]).IsEmpty);
            foreach(ushort phase in new ushort[]{1,2,3,8})
            {
                var room=definition.Start with {Monsters=[definition.Start.Monsters[0] with {HellPhase=phase}]};
                // These phase markers belong to the existing Wisdom actor
                // contract; ordinary dungeon identities must reject them.
                var special=definition with {Id=LocalWisdomRules.Dungeon,Start=room,Rooms=[room]};
                var specialCatalog=LocalDungeonDropCatalog.Parse(Common,primary,[normalItem,hellItem],[special],secondary:sources);
                Check.True(specialCatalog.Roll(Run(special),402,room.Monsters[0]).IsEmpty);
            }
        }
        return Task.CompletedTask;
    }
}
