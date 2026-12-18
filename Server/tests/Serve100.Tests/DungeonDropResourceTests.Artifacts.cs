using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    private static Task ArtifactChannels()
    {
        string script=Equipment.Replace("\r\n","\n").Replace("[minimum level]\n1\n","")
            .Replace("`[weapon]` 18","`[artifact red]` 15").Replace("[rarity]\n0","[rarity]\n2");
        var artifact=Candidate(63503,script);
        Check.True(artifact.Creature&&artifact.Equipment&&artifact.Template is null&&artifact.Artifact is not null);
        Check.Equal(1,artifact.MinimumLevel);Check.Equal((ushort)27,artifact.Artifact!.WornSlot);
        Check.True(Candidate(63503,script.Replace("[free]","[sealing]")).Artifact!.InitialSealed);
        var unsupported=Candidate(63504,script+"\n[usable period]\n1\n");
        Check.True(unsupported.Creature&&unsupported.Artifact is null&&unsupported.CreationWeight==1);
        Check.True(Candidate(63504,script+"\n[daily delete item]\n1\n").Artifact is null);
        Check.True(Candidate(63504,script+"\n[weekly delete item]\n1\n").Artifact is null);
        string rare="0 0 1000000 1000000 1000001 1000002 1000003 1000004\n";
        string primary=Regex.Replace(NativeGround.Replace("\r\n","\n"),@"(?s)(\[basis of rarity dicision\]\n).*?(?=\[party member)",
            match=>match.Groups[1].Value+string.Concat(Enumerable.Repeat(rare,4)))
            .Replace("1 5 10000 10000 10000 10000 0","1 5 0 0 10000 0 10000")
            .Replace("[item drop ref table]\n5 0 3","[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3");
        var definition=Definition();var character=new LocalCharacter(1,0,"Artifact",0,50,0,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,DefinitionHash)
            {Gameplay=LocalGameplayProfile.Empty with {Progression=LocalProgressionState.Empty with {LuckPoints=100000}}};
        var luck=LocalDungeonLuckParameters.Parse(LuckSource,DefinitionHash);
        var catalog=LocalDungeonDropCatalog.Parse(Common,primary,[artifact],[definition],luck:luck);
        for(uint seed=0;seed<32;seed++)
        {
            var plan=catalog.Plan(Run(definition,seed),402,definition.Start.Monsters[0],character);
            Check.Equal(2,plan.Rewards.Length);Check.True(plan.Rewards.All(r=>r.Artifact==artifact.Artifact&&!r.IsGold));
            Check.True(plan.Luck!.Debits.IsEmpty);Check.Equal(100000,plan.Luck.After);
            foreach(var reward in plan.Rewards)LocalDungeonDropRules.ValidateReward(reward);
        }
        string extra=primary.Replace("1 5 0 0 10000 0 10000","1 5 0 0 0 0 10000");
        var secondary=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",extra,DefinitionHash)]);
        catalog=LocalDungeonDropCatalog.Parse(Common,primary,[artifact],[definition],secondary:secondary,luck:luck);
        Check.Equal(1,catalog.Roll(Run(definition),402,definition.Start.Monsters[0]).Length);
        // Failed acquisition retains its selected weight; it does not trigger
        // a fresh ordinary item roll. Creature pets remain unsupported here.
        catalog=LocalDungeonDropCatalog.Parse(Common,primary,[unsupported],[definition],secondary:secondary);
        Check.True(catalog.Roll(Run(definition),402,definition.Start.Monsters[0]).IsEmpty);
        return Task.CompletedTask;
    }
}
