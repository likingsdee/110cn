using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExileResourceTests
{
    private static readonly uint[][] Ids=[[100000377,100000490,100000379,100000380,100000381],
        [100000382,100000383,100000384,100000385,100000386],[100002664,100002665,100002666,100002667,100002668]];
    private const string Map="[monster]\n42 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile resources preserve three native modes five dungeon kinds counters and buff source fields",Modes);
        yield return("Exile resources reject missing maps duplicated modes malformed kinds and counter drift",Malformed);
        yield return("Exile fixed final reward display lists do not authorize ordinary rewards",FinalDisplay);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Exile PVF prepares fifteen dungeons all native rooms and mode-specific counters",Actual);}
    private static Task Modes()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepare());
        Check.True(catalog.Modes.Select(m=>m.Mode).SequenceEqual(new ushort[]{0,2,6}));
        Check.True(catalog.Get(1) is null&&catalog.FindDungeon(1) is null);
        for(int i=0;i<3;i++)
        {
            var mode=catalog.Modes[i];Check.True(mode.Dungeons.Select(d=>d.Dungeon.Id).SequenceEqual(Ids[i]));
            Check.True(mode.Dungeons.Select(d=>d.Kind).SequenceEqual(new byte[]{0,0,0,1,2}));
            Check.Equal((uint)(i==1?100000386:100000381),mode.Rules.EntryCountDungeonId);
            Check.Equal((byte)(i==0?4:1),mode.Rules.MinimumMembers);Check.Equal((ushort)30,mode.Rules.NeedFatigue);
            Check.Equal(3600,mode.Rules.PlayTimeSeconds);Check.Equal(1,mode.Rules.DailyEntryLimit);
            Check.Equal(2,mode.Rules.WeeklyEntryLimit);Check.Equal(1,mode.Rules.WeeklyBossRewardLimit);
            Check.Equal(new LocalExileAreaPosition(93,1,990,328),mode.Rules.RecruitingArea);
            Check.Equal(new LocalExileAreaPosition(93,2,700,260),mode.Rules.WaitingArea);
            Check.Equal((byte)100,mode.Rules.MinimumLevel);Check.Equal(64,mode.SourceHash.Length);
            foreach(var dungeon in mode.Dungeons)
            {
                Check.Equal((byte)4,dungeon.Dungeon.Difficulty);Check.Equal((ushort)0,dungeon.Dungeon.EntryFatigueCost);
                Check.Equal((ushort)0,dungeon.Dungeon.RoomFatigueCost);Check.True(!dungeon.Dungeon.UsesOrdinaryRewards);
                Check.True(!dungeon.Dungeon.UsesOrdinaryMonsterDrops);Check.Equal(600,dungeon.TimeLimitSeconds);
                Check.Equal(64,dungeon.SourceHash.Length);Check.Equal(1,dungeon.Dungeon.Rooms.Length);
            }
        }
        var shared=catalog.Get(0)!.SharedRules;Check.Equal((uint)109010897,shared.LastBossMonsterId);
        Check.Equal(35,shared.SubDungeonActiveBuffRate);Check.Equal(25,shared.SubDungeonPassiveBuffRate);
        Check.Equal(100,shared.ActiveBuff.MaximumGauge);Check.Equal(2,shared.ActiveBuff.MaximumCount);
        Check.Equal(100,shared.ActiveBuff.StartGauge);Check.Equal(700,shared.ActiveBuff.DecreaseDelayMilliseconds);
        Check.Equal(60000,shared.ActiveBuff.CooltimeMilliseconds);Check.Equal(1,shared.ActiveBuff.EnableDeadConditionRaw);
        Check.True(shared.ActiveBuff.PassiveObjectIds.SequenceEqual(new uint[]{109070237,109070239}));
        Check.Equal(67,shared.MovieTimeSeconds);Check.Equal(300,shared.DisconnectWaitTimeSeconds);
        Check.Equal((uint)10318001,shared.DisconnectRetryItemId);Check.Equal(5,shared.ReturnToVillageTimeSeconds);
        Check.True(shared.SourceText.Contains("[decrese delay]",StringComparison.Ordinal));return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("[type] 6","[type] 2",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("1 100000380","0 100000380",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("[incount dungeon index] 100000381","[incount dungeon index] 100000386",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(readMap:_=>throw new InvalidDataException("Missing indexed map")));
        Check.Throws<InvalidDataException>(()=>Catalog(knownMonster:_=>false));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("[max gauge] 100","[max gauge] -1",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon().Replace("[start map] 0 0","[start map] 9 9",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon()+"[maze info]\n"));return Task.CompletedTask;
    }
    private static Task FinalDisplay()
    {
        var catalog=Catalog(finalList:true);var final=catalog.Get(0)!.Dungeons[4];
        Check.Equal(5,final.SourceDifficultyDropItems.Length);
        Check.True(final.SourceDifficultyDropItems.All(row=>row.SequenceEqual(new uint[]{10317940,10317941})));
        Check.True(final.Dungeon.DifficultyDropItems.IsEmpty&&!final.Dungeon.UsesOrdinaryRewards);
        Check.Throws<InvalidDataException>(()=>Catalog(finalList:true,firstFinal:Dungeon()+"[difficulty dropitem list]\n[item info] 10317940\n[/difficulty dropitem list]\n"));
        Check.True(catalog.Get(0)!.SourceHash!=Catalog().Get(0)!.SourceHash);return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalExileCatalog(resources);Check.Equal(3,catalog.Prepare());
        foreach(var mode in catalog.Modes)
        {
            Check.True(mode.Dungeons.Select(d=>d.Dungeon.Rooms.Length).SequenceEqual(new[]{5,4,5,4,2}));
            Check.Equal(mode.Mode==2?6:4,mode.Dungeons[0].SourceCoinLimit);
            Check.True(mode.Dungeons[4].Dungeon.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.Code==109010897));
            Check.Equal(5,mode.Dungeons[4].SourceDifficultyDropItems.Length);
        }
        return Task.CompletedTask;
    }
    internal static LocalExileCatalog Catalog(string? rules=null,string? firstDungeon=null,Func<uint,string>? readMap=null,
        Func<uint,bool>? knownMonster=null,bool finalList=false,string? firstFinal=null)
    {
        var dungeons=Ids.SelectMany(row=>row).ToDictionary(id=>id,_=>Dungeon());
        if(firstDungeon is not null)dungeons[Ids[0][0]]=firstDungeon;
        if(finalList)foreach(var row in Ids)dungeons[row[4]]+=DisplayList();
        if(firstFinal is not null)dungeons[Ids[0][4]]=firstFinal;
        return LocalExileCatalog.Parse(rules??Rules(),dungeons,readMap??(_=>Map),knownMonster??(_=>true));
    }
    private static string Dungeon()=>"[minimum required level] 100\n[basis level] 135\n[difficulty] 4\n[designate dungeon difficulty] 4\n[coin limit] 4\n[limit time] 600\n[no fatigue]\n[dungeon type] `Mt range of exile`\n[maze info]\n[size] 1 1\n[greed] `AA`\n[map specification]\n`boss` 0 0 101\n[/map specification]\n[start map] 0 0\n[/start map]\n[boss map] 0 0\n[/boss map]\n";
    private static string DisplayList()=>"[difficulty dropitem list]\n"+string.Concat(Enumerable.Repeat("[item info] 10317940 10317941\n",5))+"[/difficulty dropitem list]\n";
    private static string Rules()
    {
        var text=new StringBuilder("[last boss index] 109010897\n[movie time] 67\n[disconnect wait time] 300\n[disconnect retry item] 10318001\n[sub dungeon active buff rate] 35\n[sub dungeon passive buff rate] 25\n[active buff]\n[symbol] `active_buff`\n[max gauge] 100\n[max count] 2\n[start gauge] 100\n[decrese delay] 700\n[cooltime] 60000\n[enable dead condition] 1\n[passive index] 109070237 109070239\n[/active buff]\n[return to village time] 5\n[dungeon table]\n");
        for(int i=0;i<3;i++)
        {
            text.Append("[dungeon]\n[type] ").Append(new[]{0,2,6}[i]).Append("\n[list]\n");
            for(int j=0;j<5;j++)text.Append(j<3?0:j-2).Append(' ').Append(Ids[i][j]).Append('\n');
            text.Append("[/list]\n[party member count] ").Append(i==0?4:1)
                .Append("\n[play time] 3600\n[need fatigue] 30\n[limit daily enter count] 1\n[limit weekly enter count] 2\n[limit weekly boss reward count] 1\n[limit level] 100\n[incount dungeon index] ")
                .Append(i==1?100000386:100000381).Append("\n[waiting area] 93 2 700 260\n[recruiting area] 93 1 990 328\n[expectation reward]\n10317940 10317941\n[/expectation reward]\n[/dungeon]\n");
        }
        return text.Append("[/dungeon table]\n").ToString();
    }
}
