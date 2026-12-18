using Serve100.Infrastructure.Resources;
using Serve100.Game;
using System.Collections.Immutable;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    private const string LuckSource="""
        [point per fatigue]
        10
        [event point per fatigue]
        5
        [point per play time]
        10 10
        [luck point]
        0 1499 3000 1500 4999 7000 5000 6499 10000 6500 8499 15000
        8500 14999 20000 15000 24999 30000 25000 99999 40000 100000 999999 800000
        [luck point deduction rare]
        1 15 2000 3000 4000 7000 16 30 2000 3500 5000 8000
        31 40 2500 3500 5000 8000 41 99 3000 4000 5500 8500
        [luck point deduction unique]
        1 99 2000 3000 4000 7000
        [luck point deduction gap]
        99 11 10 6 5 -5 -6 -99
        """;

    private static Task LuckParameters()
    {
        string hash=new('A',64);
        var p=LocalDungeonLuckParameters.Parse(LuckSource,hash);
        Check.Equal(10,p.PointsPerFatigue);Check.Equal(10,p.PointsPerPlayInterval);Check.Equal(10,p.PlayIntervalMinutes);
        Check.Equal(8,p.Bands.Length);Check.Equal(4,p.RareDeduction.Length);Check.Equal(1,p.UniqueDeduction.Length);
        foreach(var (points,expected) in new[]{(0,3000),(1499,3000),(1500,7000),(4999,7000),(5000,10000),
            (24999,30000),(25000,40000),(99999,40000),(100000,800000),(999999,800000),(1000000,0)})
            Check.Equal(expected,p.LookupMultiplier(points));
        foreach(var (level,gap,expected) in new[]{(15,11,2000),(15,10,3000),(15,6,3000),(15,5,4000),
            (16,6,3500),(30,0,5000),(31,11,2500),(41,0,5500),(99,0,5500),(100,0,0),(100,20,0)})
            Check.Equal(expected,p.LookupRareDeduction(level,gap));
        // The loader stores upper bounds. A lower-bound gap is not a new
        // eligibility guard, and changing the unused final pair cannot choose
        // a different bucket for an absolute grade difference.
        var upper=LocalDungeonLuckParameters.Parse(LuckSource.Replace("16 30","20 30"),hash);
        Check.Equal(3500,upper.LookupRareDeduction(16,6));
        var final=LocalDungeonLuckParameters.Parse(LuckSource.Replace("-6 -99","-7 -100"),hash);
        Check.Equal(5500,final.LookupRareDeduction(99,0));Check.True(final.Hash!=p.Hash);
        var large=LocalDungeonLuckParameters.Parse(LuckSource.Replace("1 15 2000","1 15 20000"),hash);
        Check.Equal(20000,large.LookupRareDeduction(15,11));
        Check.Equal(p.Hash,LocalDungeonLuckParameters.Parse(LuckSource.Replace("\n","\r\n"),hash).Hash);
        Check.True(p.Hash!=LocalDungeonLuckParameters.Parse(LuckSource,new string('B',64)).Hash);
        Check.Equal(p.Hash,LocalDungeonLuckParameters.Parse(LuckSource.Replace("[event point per fatigue]\n5","[event point per fatigue]\n999"),hash).Hash);
        foreach(string invalid in new[]{LuckSource.Replace("10 10","10"),LuckSource.Replace("99 11 10 6 5 -5 -6 -99","99 11"),
            LuckSource.Replace("[point per fatigue]","[not point per fatigue]"),LuckSource+"\n[point per fatigue]\n10",
            LuckSource.Replace("0 1499 3000","0 1499 -1"),LuckSource.Replace("1500 4999 7000","1500 1499 7000"),
            LuckSource.Replace("1 15 2000","1 15 invalid"),LuckSource.Replace("1 15 2000","1 15 -1"),
            LuckSource.Replace("99 11 10 6","99 11 12 6")})
            Check.Throws<InvalidDataException>(()=>LocalDungeonLuckParameters.Parse(invalid,hash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonLuckParameters.Parse(LuckSource,"bad"));
        Check.Throws<InvalidDataException>(()=>p.LookupMultiplier(-1));
        Check.Throws<InvalidDataException>(()=>p.LookupRareDeduction(0,0));
        Check.Throws<InvalidDataException>(()=>p.LookupRareDeduction(100,-1));
        return Task.CompletedTask;
    }
    private static Task LuckSampling()
    {
        var policy=LocalDungeonLuckParameters.Parse(LuckSource,new('A',64));
        string equipment=NativeGround.Replace("\r\n","\n").Replace("1 5 10000 10000 10000 10000 0","1 5 0 0 10000 0 0")
            .Replace("\n0 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n",
                "\n500000 900000 1000000 1000000 1000001 1000002 1000003 1000004\n")
            .Replace("[item drop ref table]\n5 0 3", "[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3");
        var candidates=Enumerable.Range(0,3).Select(r=>Candidate((uint)(120+r),Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n"+r))).ToArray();
        var definition=Definition();
        var character=new LocalCharacter(1,0,"Luck",0,50,0,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,DefinitionHash)
            {Gameplay=LocalGameplayProfile.Empty with {Progression=LocalProgressionState.Empty with {LuckPoints=100000}}};
        foreach(bool extra in new[]{false,true})
        {
            var catalog=LocalDungeonDropCatalog.Parse(Common,extra?equipment.Replace("1 5 0 0 10000 0 0","1 5 0 0 0 0 0"):equipment,
                candidates,[definition],secondary:extra?LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",equipment,DefinitionHash)]):null,luck:policy);
            Check.Equal(policy.Hash,catalog.LuckPolicy!.Hash);
            for(uint seed=0;seed<32;seed++)
            {
                var run=Run(definition,seed);var plan=catalog.Plan(run,402,definition.Start.Monsters[0],character);
                Check.Equal(122U,plan.Rewards.Single().Template!.TemplateId);
                Check.Equal(70000,plan.Luck!.After);Check.Equal(100000,plan.Luck.Before);
                Check.Equal(3000,plan.Luck.Debits.Single().Percent);
                Check.Equal(100000,character.Gameplay.Progression.LuckPoints);
                LocalDungeonLuckRules.ValidateProof(plan.Luck);
                Check.Equal(System.Text.Json.JsonSerializer.Serialize(plan),System.Text.Json.JsonSerializer.Serialize(catalog.Plan(run,402,definition.Start.Monsters[0],character)));
                var high=character with {Level=100};var highPlan=catalog.Plan(run,402,definition.Start.Monsters[0],high);
                Check.Equal(0,highPlan.Luck!.Debits.Single().Percent);Check.Equal(99999,highPlan.Luck.After);
            }
            Check.True(catalog.Plan(Run(definition) with {PartyMemberCount=2},402,definition.Start.Monsters[0],character).Luck is null);
            Check.Throws<InvalidDataException>(()=>catalog.Plan(Run(definition),402,definition.Start.Monsters[0],character with {Id=2}));
        }
        return Task.CompletedTask;
    }
}
