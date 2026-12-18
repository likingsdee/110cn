using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BlackPurgatoryDailyTests
{
    private const uint Id=100000522;
    private const string World="[dungeon]\n100000522\n[is clear quest]\n12392\n[/dungeon]\n";
    private const string Map="[monster]\n42 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n";
    private const string Dungeon="""
        [difficulty level]
        1 0 1 0 0
        [minimum required level]
        100
        [basis level]
        135
        [maze info]
        [size]
        2 1
        [greed]
        `BBEE`
        [map specification]
        `map` 0 0 101 `boss` 1 0 102
        [/map specification]
        [start map]
        0 0
        [/start map]
        [boss map]
        1 0
        [/boss map]
        [clear condition]
        [clear map]
        102 1
        [/clear condition]
        """;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Purgatory daily keeps native normal adventure fatigue and all maze variants",Variants);
        yield return("Black Purgatory daily refuses missing quest gate unsupported flags and unreachable maps",Refusals);
    }
    private static Task Variants()
    {
        var rows=LocalDungeonCatalog.ParseBlackPurgatoryDaily(Id,World,Dungeon,_=>Map,_=>true);
        Check.Equal(1,rows.Length);var definition=rows[0];
        Check.Equal(Id,definition.Id);Check.Equal((byte)100,definition.MinimumLevel);
        Check.True(definition.SelectableDifficulties.SequenceEqual(new byte[]{0,2}));
        Check.Equal((ushort)1,definition.EntryFatigueCost);Check.Equal((ushort)1,definition.RoomFatigueCost);
        Check.True(!definition.UsesOrdinaryRewards&&!definition.UsesOrdinaryMonsterDrops);
        string second=Dungeon[Dungeon.IndexOf("[maze info]",StringComparison.Ordinal)..].Replace("101","103",StringComparison.Ordinal).Replace("102","104",StringComparison.Ordinal);
        var variants=LocalDungeonCatalog.ParseBlackPurgatoryDaily(Id,World,Dungeon+"\n"+second,_=>Map,_=>true);
        Check.Equal(2,variants.Length);Check.Equal((byte)1,variants[1].MazeIndex);
        Check.True(variants[0].ResourceHash!=variants[1].ResourceHash);return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        foreach(string world in new[]{World.Replace("12392","12391",StringComparison.Ordinal),World.Replace("[is clear quest]","[in progress]",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseBlackPurgatoryDaily(Id,world,Dungeon,_=>Map,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseBlackPurgatoryDaily(Id,World,Dungeon.Replace("1 0 1 0 0","1 1 1 0 0",StringComparison.Ordinal),_=>Map,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseBlackPurgatoryDaily(Id,World,Dungeon.Replace("`BBEE`","`AAAA`",StringComparison.Ordinal),_=>Map,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseBlackPurgatoryDaily(100000521,World,Dungeon,_=>Map,_=>true));
        return Task.CompletedTask;
    }
}
