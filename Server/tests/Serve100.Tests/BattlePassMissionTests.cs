using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BattlePassMissionTests
{
    private static readonly DateTimeOffset Now=new(2026,10,19,6,0,0,TimeSpan.FromHours(8));
    internal static LocalBattlePassDefinition Definition()=>new(new string('A',64),1,2,3,
        ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,
        Enumerable.Range(1,100).Select(i=>i==100?0:1000).ToImmutableArray())
    {
        Schedule=new(Now.AddDays(-1).ToUnixTimeSeconds(),Now.AddDays(30).ToUnixTimeSeconds()),
        Missions=Enumerable.Range(1,84).ToImmutableDictionary(id=>id,id=>new LocalBattlePassMissionDefinition(id,2,200,11,"mission "+id,-1)),
        GoldenMissionExpRatio=2,WeeklyMissionRewardLimit=3,
        DailyMissionRows=[ImmutableArray.Create(1,2,3,4,5,6)],WeeklyMissionRows=[ImmutableArray.Create(23,24,25,26,27,28)],
        SeasonMissionIds=Enumerable.Range(42,30).ToImmutableArray()
    };
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass mission persisted selection refresh reset and value equality",Refresh);
        yield return("Battle Pass mission authoritative claims multiplier weekly cap and cumulative claims",Claims);
        yield return("Battle Pass mission login dedup current period and maximum-level overflow",Events);
        yield return("Battle Pass PVF mission tuple and complete row selection reject ambiguity",Catalog);
    }
    private static Task Refresh()
    {
        var definition=Definition();var first=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,definition,Now,new Random(7));
        LocalBattlePassMissionRules.ValidateRefresh(LocalBattlePassState.Empty,first,definition,Now);
        Check.Equal(6,first.MissionState.Daily.Length);Check.Equal(6,first.MissionState.Weekly.Length);Check.Equal(30,first.MissionState.Season.Length);
        var json=JsonSerializer.Serialize(first);var restored=JsonSerializer.Deserialize<LocalBattlePassState>(json)!;
        Check.Equal(first,restored);Check.Equal(first.GetHashCode(),restored.GetHashCode());
        Check.Equal(first,LocalBattlePassMissionRules.Refresh(restored,definition,Now.AddHours(23),new Random(99)));
        Check.Equal(Now.AddDays(-1).ToUnixTimeSeconds(),LocalBattlePassMissionRules.DailyPeriod(Now.AddSeconds(-1)));
        Check.Equal(Now.AddDays(-7).ToUnixTimeSeconds(),LocalBattlePassMissionRules.WeeklyPeriod(Now.AddSeconds(-1)));
        var progressed=LocalBattlePassMissionRules.Apply(first,definition,new(11,1),Now);
        var next=LocalBattlePassMissionRules.Refresh(progressed,definition,Now.AddDays(1),new Random(10));
        LocalBattlePassMissionRules.ValidateRefresh(progressed,next,definition,Now.AddDays(1));
        Check.True(next.MissionState.Daily.All(r=>r.Progress==0));Check.True(next.MissionState.Weekly.All(r=>r.Progress==1));
        Check.True(next.MissionState.Season.All(r=>r.Progress==1));
        var nextWeek=LocalBattlePassMissionRules.Refresh(next,definition,Now.AddDays(7),new Random(20));
        Check.True(nextWeek.MissionState.Weekly.All(r=>r.Progress==0));Check.True(nextWeek.MissionState.Season.SequenceEqual(next.MissionState.Season));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Refresh(next,definition,Now,new Random(1)));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidateRefresh(first,first with {Experience=1},definition,Now));
        var forged=first with {MissionState=first.MissionState with {Daily=first.MissionState.Daily.Reverse().ToImmutableArray()}};
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidateRefresh(first,forged,definition,Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidateRefresh(LocalBattlePassState.Empty,forged,definition,Now));
        return Task.CompletedTask;
    }
    private static Task Claims()
    {
        var definition=Definition();definition=definition with {Missions=definition.Missions.SetItem(71,new(71,200,4000,36,"daily count",0))};
        var state=LocalBattlePassMissionRules.Refresh(new(Certificate:true,Season:definition.ResourceHash),definition,Now,new Random(1));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Daily,1,Now));
        state=LocalBattlePassMissionRules.Apply(state,definition,new(11,2),Now);
        state=LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Daily,1,Now);
        Check.Equal(400,state.Experience);Check.Equal(1,state.MissionState.SeasonDailyClaims);
        Check.Equal(1,state.MissionState.Season.Single(r=>r.Id==71).Progress);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Daily,1,Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Weekly,1,Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,(LocalBattlePassMissionGroup)3,1,Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Daily,20,Now));
        foreach(int id in new[]{23,24,25})state=LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Weekly,id,Now);
        Check.Equal(2,state.Level);Check.Equal(0,state.Experience);Check.Equal(3,state.MissionState.WeeklyClaims);
        Check.Equal(3,state.MissionState.SeasonWeeklyClaims);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Claim(state,definition,LocalBattlePassMissionGroup.Weekly,26,Now));
        var next=LocalBattlePassMissionRules.Refresh(state,definition,Now.AddDays(7));
        Check.Equal(0,next.MissionState.WeeklyClaims);Check.Equal(3,next.MissionState.SeasonWeeklyClaims);
        Check.Equal(1,next.MissionState.Season.Single(r=>r.Id==71).Progress);
        return Task.CompletedTask;
    }
    private static Task Events()
    {
        var definition=Definition();definition=definition with {Missions=definition.Missions.SetItem(23,new(23,3,4500,30,"login",-1))};
        var state=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,definition,Now,new Random(1));
        state=LocalBattlePassMissionRules.Apply(state,definition,new(30),Now);
        Check.Equal(1,state.MissionState.Weekly.Single(r=>r.Id==23).Progress);
        Check.Equal(state,LocalBattlePassMissionRules.Apply(state,definition,new(30),Now.AddHours(23)));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Apply(state,definition,new(30,2),Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Apply(state,definition,new(36,1,0),Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Apply(state,definition,new(11),Now.AddDays(1)));
        state=LocalBattlePassMissionRules.Refresh(state,definition,Now.AddDays(1));
        state=LocalBattlePassMissionRules.Apply(state,definition,new(30),Now.AddDays(1));
        Check.Equal(2,state.MissionState.Weekly.Single(r=>r.Id==23).Progress);
        Check.Equal(state,LocalBattlePassMissionRules.Apply(state,definition,new(11,1,7),Now.AddDays(1)));
        var cap=LocalBattlePassMissionRules.AddExperience(state with {Level=99,Experience=900},definition,1200);
        Check.Equal(100,cap.Level);Check.Equal(1100,cap.Experience);
        cap=LocalBattlePassMissionRules.AddExperience(cap,definition,10000);Check.Equal(11100,cap.Experience);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.AddExperience(cap with {Experience=int.MaxValue},definition,1));
        return Task.CompletedTask;
    }
    private static Task Catalog()
    {
        var definition=Definition();string text=string.Join("\n",definition.Missions.Values.OrderBy(m=>m.Id).Select(m=>$"[mission]\n{m.Id} {m.Target} {m.Experience} {m.EventType} `title 50` {m.Parameter}\n[/mission]"))
            +"\n[golden mission exp ratio]\n2\n[weekly mission reward limit]\n3\n[daily mission]\n1 2 3 4 5 6\n[/daily mission]\n[weekly mission]\n23 24 25 26 27 28 23 24 25 26 28 28\n[/weekly mission]\n[season mission]\n"
            +string.Join(' ',Enumerable.Range(42,30))+"\n[/season mission]\n";
        var parsed=LocalBattlePassMissionCatalog.Apply(definition,text);
        Check.Equal(84,parsed.Missions.Count);Check.Equal("title 50",parsed.Missions[1].Title);Check.Equal(2,parsed.GoldenMissionExpRatio);
        Check.Equal(2,parsed.WeeklyMissionRows.Length);
        for(int seed=0;seed<20;seed++)
        {
            var sampled=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,parsed,Now,new Random(seed));
            Check.True(sampled.MissionState.Weekly.Select(r=>r.Id).SequenceEqual(new[]{23,24,25,26,27,28}));
        }
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,
            parsed with {WeeklyMissionRows=[ImmutableArray.Create(23,24,25,26,28,28)]},Now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionCatalog.Apply(definition,text.Replace("1 2 200 11 `title 50` -1","1 2 200 11 `title 50` -1 99",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionCatalog.Apply(definition,text+"[mission]\n1 1 1 1 `duplicate` -1\n[/mission]\n"));
        var custom=parsed with {Missions=parsed.Missions.Add(500,new(500,1,100,11,"custom daily",-1)),DailyMissionRows=[ImmutableArray.Create(500,2,3,4,5,6)]};
        var customSelection=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,custom,Now,new Random(3));
        Check.Equal(500,customSelection.MissionState.Daily[0].Id);
        LocalBattlePassMissionRules.ValidateRefresh(LocalBattlePassState.Empty,customSelection,custom,Now);
        return Task.CompletedTask;
    }
}
