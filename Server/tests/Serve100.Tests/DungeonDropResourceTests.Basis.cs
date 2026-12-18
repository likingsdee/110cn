using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task DungeonBasisProbability()
    {
        const string common="[gold drop ref table]\n3 31 0 5 44 0\n";
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        const string hit="10000 10000 0 0 0",miss="0 0 0 0 0";
        string Table(string low,string high)=>"[drop prob count]\n2\n[drop prob]\n1 3 "+low+"\n4 5 "+high
            +"\n[basis of rarity dicision]\n"+string.Join('\n',Enumerable.Repeat(rarity,4))
            +"\n[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",25))
            +"\n[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
            +"\n[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
            +"\n[item drop ref table]\n1 0 0 2 0 0 3 0 1 4 0 0 5 0 1\n";
        var items=new[]{StackCandidate(31,Stackable.Replace("\r\n","\n").Replace("[grade]\n5","[grade]\n3")),StackCandidate(51)};
        foreach(string path in new[]{"primary","etc/itemdropinfo_monseter_extra.etc"})
        {
            LocalDungeonDropCatalog Catalog(LocalDungeonDefinition definition,bool reverse=false)
            {
                string table=reverse?Table(hit,miss):Table(miss,hit);
                return LocalDungeonDropCatalog.Parse(common,path=="primary"?table:Table(miss,miss),items,[definition],
                    secondary:path=="primary"?null:LocalDungeonSecondaryDropSource.Parse([(path,table,DefinitionHash)]));
            }
            void CheckResult(byte monsterLevel,byte basis,uint expectedGold,uint expectedItem,bool reverse=false)
            {
                var definition=Definition(monsterLevel) with {BasisLevel=basis};
                var catalog=Catalog(definition,reverse);
                var run=Run(definition) with {RewardLevel=99};
                for(uint seed=0;seed<16;seed++)
                {
                    var rewards=catalog.Roll(run with {Seed=seed},402,definition.Start.Monsters[0]);
                    Check.True(rewards.SequenceEqual(catalog.Roll(run with {Seed=seed},402,definition.Start.Monsters[0])));
                    if(expectedItem==0)Check.True(rewards.IsEmpty,"Missing/zero dungeon probability cannot fall back to the monster row");
                    else
                    {
                        bool primary=path=="primary";
                        Check.Equal(primary?2:1,rewards.Length);
                        if(primary)Check.Equal(expectedGold,rewards.Single(row=>row.Template is null).Gold);
                        else Check.True(rewards.All(row=>row.Gold==0),"MonsterExtra does not sample its copied gold column");
                        Check.Equal(expectedItem,rewards.Single(row=>row.Template is not null).Template!.TemplateId);
                    }
                }
            }
            CheckResult(3,5,31,31); // Higher dungeon probability; lower monster amount and item grade.
            CheckResult(5,3,0,0);
            CheckResult(5,3,44,51,reverse:true); // Lower dungeon probability with higher monster pool.
            CheckResult(5,8,0,0); // No probability row at this explicit dungeon basis.
            CheckResult(5,0,44,51); // Legacy definition without resource basis.
            var frozen=Definition() with {BasisLevel=3};
            var catalog=Catalog(frozen);
            Check.True(catalog.Hash!=Catalog(frozen with {BasisLevel=5}).Hash);
            Check.Throws<InvalidDataException>(()=>catalog.Roll(Run(frozen with {BasisLevel=5}),402,frozen.Start.Monsters[0]));
        }
        // Object probability selection has a different caller; this fix must
        // not move its level to the ordinary-monster dungeon basis.
        var room=Definition().Start with {PassiveObjectCodes=[13099]};
        var objectDefinition=Definition() with {BasisLevel=3,Start=room,Rooms=[room]};
        var objectSource=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_object.etc",Table(miss,hit),DefinitionHash)]);
        var objects=LocalDungeonDropCatalog.Parse(common,Table(miss,miss),items,[objectDefinition],secondary:objectSource);
        var objectRewards=objects.RollObject(Run(objectDefinition) with {RewardLevel=5},room,13099);
        Check.Equal(44U,objectRewards.Single(row=>row.Template is null).Gold);
        Check.Equal(51U,objectRewards.Single(row=>row.Template is not null).Template!.TemplateId);
        return Task.CompletedTask;
    }
}
