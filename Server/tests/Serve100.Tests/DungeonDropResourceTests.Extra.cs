using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task ExtraSelection()
    {
        const string common="[gold drop ref table]\n5 51 0\n";
        string Table(string chances,int rarity)
        {
            string thresholds=string.Join(' ',Enumerable.Range(0,8).Select(index=>index<rarity?0:1_000_000));
            return "[drop prob count]\n1\n[drop prob]\n1 5 "+chances
                +"\n[basis of rarity dicision]\n"+string.Join('\n',Enumerable.Repeat(thresholds,4))
                +"\n[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",25))
                +"\n[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
                +"\n[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
                +"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 1\n";
        }
        var material=StackCandidate(11);
        var equipment=Candidate(21);
        var recipe=StackCandidate(31,Stackable.Replace("`[material]` 0","`[recipe]` 1"));
        string rareStack=Stackable.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n1");
        var extra=StackCandidate(41,rareStack);
        var extraRecipe=StackCandidate(51,rareStack.Replace("`[material]` 0","`[recipe]` 1"));
        Check.True(extra.Rarity==1&&extra.Template is not null&&extraRecipe.Rarity==1&&extraRecipe.Template is not null);
        var definition=Definition();
        var independent=LocalIndependentDropCatalog.Parse("[independent drop]\n"
            +"0 1 0 1000000 1000000 1000000 1000000 1000000 1 1 1 1 1 0 0 -1 1\n[list]\n91 1\n[/list]\n[/independent drop]",
            [Candidate(91).Template!]);
        var monsterSource=LocalMonsterTemplateDropCatalog.Parse([(1U,"[item]\n92 10000\n[/item]\n")],[StackCandidate(92).Template!]);
        LocalDungeonDropCatalog Catalog(string extraChances,int extraRarity=1,LocalDungeonDropCandidate? selected=null,bool multiple=false,bool separate=false)
        {
            var rows=new[]{material,equipment,recipe,selected??extra}.AsEnumerable();
            if(multiple)rows=rows.Append(extraRecipe);
            return LocalDungeonDropCatalog.Parse(common,Table("10000 10000 10000 10000 0",0),rows,[definition],
                secondary:LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",Table(extraChances,extraRarity),DefinitionHash)]),
                monsterTemplates:separate?monsterSource:null,independentDrops:separate?independent:null);
        }
        var success=Catalog("10000 10000 0 0 0");
        var unsupported=Catalog("10000 10000 0 0 0",selected:extra with {Template=null});
        var goldColumnOnly=Catalog("10000 0 0 0 0");
        var emptyPool=Catalog("10000 10000 0 0 0",extraRarity:2);
        var multiple=Catalog("10000 10000 0 10000 0",multiple:true);
        for(uint seed=0;seed<32;seed++)
        {
            var run=Run(definition,seed);
            foreach(var catalog in new[]{success,unsupported,goldColumnOnly,emptyPool,multiple})
            {
                var rewards=catalog.Roll(run,402,definition.Start.Monsters[0]);
                Check.True(rewards.SequenceEqual(catalog.Roll(run,402,definition.Start.Monsters[0])));
                Check.Equal(51U,rewards.Single(row=>row.Template is null).Gold);
                var items=rewards.Where(row=>row.Template is not null).ToArray();
                if(ReferenceEquals(catalog,success))
                {
                    Check.Equal(1,items.Length);Check.Equal(41U,items[0].Template!.TemplateId);
                    Check.Equal(41U,rewards[0].Template!.TemplateId); // Extra precedes the retained main gold.
                }
                else if(ReferenceEquals(catalog,unsupported))Check.Equal(0,items.Length);
                else if(ReferenceEquals(catalog,multiple))
                {
                    Check.Equal(2,items.Length);Check.True(items.All(row=>row.Template!.TemplateId is 41 or 51));
                    Check.True(items.Any(row=>row.Template!.TemplateId==51));
                }
                else
                {
                    // A copied gold field and an empty item pool do not set done.
                    Check.Equal(3,items.Length);Check.True(items.All(row=>row.Template!.TemplateId is 11 or 21 or 31));
                }
            }
        }
        Check.True(success.Hash!=unsupported.Hash);
        Check.Throws<InvalidDataException>(()=>success.Roll(Run(definition),403,definition.Start.Monsters[0]));
        // The done flag belongs only to the ordinary/extra pair. It must not
        // consume independent records or the monster's own item source.
        foreach(bool supported in new[]{true,false})
        {
            var catalog=Catalog("10000 10000 0 0 0",selected:supported?extra:extra with {Template=null},separate:true);
            var rewards=catalog.Roll(Run(definition),402,definition.Start.Monsters[0]);
            var ids=rewards.Where(row=>row.Template is not null).Select(row=>row.Template!.TemplateId).Order().ToArray();
            Check.True(ids.SequenceEqual(supported?new uint[]{41,91,92}:new uint[]{91,92}));
            Check.Equal(51U,rewards.Single(row=>row.Template is null).Gold);
        }
        return Task.CompletedTask;
    }
}
