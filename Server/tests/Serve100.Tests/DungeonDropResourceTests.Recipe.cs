using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private static Task RecipeChannels()
    {
        var recipe=StackCandidate(21,Stackable.Replace("`[material]` 0","`[recipe]` 1"));
        var material=StackCandidate(22);
        var throwable=StackCandidate(23,Stackable.Replace("`[material]` 0","`[throw]` 1"));
        var unsupported=StackCandidate(24,Stackable.Replace("`[material]` 0","`[recipe]` 2"));
        Check.True(recipe.Recipe&&unsupported.Recipe);
        Check.True(!material.Recipe&&!throwable.Recipe&&unsupported.Template is null);
        var room=Definition().Start with {PassiveObjectCodes=[13099]};
        var definition=Definition() with {Start=room,Rooms=[room]};
        var run=Run(definition) with {RewardLevel=5};
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string zero=NativeGround.Replace("10000 10000 10000 10000 0","0 0 0 0 0");
        string Table(string probabilities)=>"[drop prob count]\n1\n[drop prob]\n1 5 "+probabilities
            +"\n[basis of rarity dicision]\n"+string.Join('\n',Enumerable.Repeat(rarity,4))
            +"\n[dungeon difficulty drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",25))
            +"\n[party member drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
            +"\n[monster type drop bonusrate]\n"+string.Join(' ',Enumerable.Repeat("1",20))
            +"\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3\n";
        foreach(string path in new[]{"primary","etc/itemdropinfo_monseter_extra.etc","etc/itemdropinfo_object.etc"})
        {
            LocalDungeonDropCatalog Catalog(string probabilities,params LocalDungeonDropCandidate[] rows)
            {
                string table=Table(probabilities);
                return LocalDungeonDropCatalog.Parse(Common,path=="primary"?table:zero,rows,[definition],
                    secondary:path=="primary"?null:LocalDungeonSecondaryDropSource.Parse([(path,table,DefinitionHash)]));
            }
            ImmutableArray<LocalDungeonDropReward> Draw(LocalDungeonDropCatalog catalog,uint seed=0)
                =>path.Contains("object",StringComparison.Ordinal)?catalog.RollObject(run with {Seed=seed},room,13099)
                    :catalog.Roll(run with {Seed=seed},402,room.Monsters[0]);
            var dedicated=Catalog("0 0 0 10000 0",recipe,material,throwable);
            var noRecipe=Catalog("0 0 0 10000 0",material,throwable);
            for(uint seed=0;seed<32;seed++)
            {
                var reward=Draw(dedicated,seed).Single();
                Check.Equal(21U,reward.Template!.TemplateId);Check.Equal(1U,reward.StackCount);
                Check.True(reward.PvfDungeonReward);LocalDungeonDropRules.ValidateReward(reward);
                Check.True(Draw(noRecipe,seed).IsEmpty,"An empty recipe pool must not borrow generic materials");
            }
            // Recipe eligibility is additive across independently hit channels.
            Check.Equal(2,Draw(Catalog("0 10000 0 10000 0",recipe)).Length);
            Check.Equal(21U,Draw(Catalog("0 10000 0 0 0",recipe)).Single().Template!.TemplateId);
            // Unsupported recipes keep their weight; material cannot absorb it.
            var weighted=Catalog("0 0 0 10000 0",recipe,unsupported,material with {CreationWeight=uint.MaxValue});
            bool hit=false,empty=false;
            for(uint seed=0;seed<64;seed++)
            {
                var rewards=Draw(weighted,seed);
                Check.True(rewards.SequenceEqual(Draw(weighted,seed)));
                if(rewards.IsEmpty)empty=true;
                else {hit=true;Check.Equal(21U,rewards.Single().Template!.TemplateId);}
            }
            Check.True(hit&&empty,"Unsupported recipe selection must not reroll or select a material");
            Check.True(dedicated.Hash!=Catalog("0 0 0 10000 0",recipe with {Recipe=false},material,throwable).Hash);
            Check.Throws<InvalidDataException>(()=>Catalog("0 0 0 10000 0",Candidate() with {Recipe=true}));
        }
        return Task.CompletedTask;
    }
}
