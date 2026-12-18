using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NativeDungeonSpecialRewardResourceTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Source="""
[dungeon special reward add]
[dungeon]
100000002 0 1 1 10313357 0 0 85195 0 1 10313337 0 0 14805 1 1 490014461 1 0 10000 0 1 0
[/dungeon]
[/dungeon special reward add]
[dungeon account]
100000417 2 100000418 100000419 5 0 10316979 0 0 10000 0 1
[/dungeon account]
[adventure level add reward]
100000002 15 40 10313056 3 100000176 25 40 10313057 1
[/Adventure level add reward]
""";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native special reward source preserves dungeon account and adventure rows",Parse);
        yield return("Native special reward source rejects malformed account and adventure rows",Rejects);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    { yield return("Actual dungeonspecialreward source preserves account and adventure rows",Actual); }

    private static Task Parse()
    {
        var snapshot=LocalDungeonSpecialRewardNativeSource.Parse(Source,Hash);
        Check.Equal(3,snapshot.DungeonRewards.Length);
        Check.Equal((byte)1,snapshot.DungeonRewards[2].Kind);
        Check.Equal(1,snapshot.AccountRewards.Length);
        Check.Equal((uint)100000418,snapshot.AccountRewards[0].DungeonAliases[0]);
        Check.Equal((uint)10316979,snapshot.AccountRewards[0].Rewards[0].Item);
        Check.Equal(2,snapshot.AdventureRewards.Length);
        Check.Equal((uint)40,snapshot.AdventureRewards[0].MaximumLevel);
        Check.Equal((uint)10313057,snapshot.AdventureRewards[1].Item);
        Check.Equal(64,snapshot.Hash.Length);
        return Task.CompletedTask;
    }

    private static Task Rejects()
    {
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardNativeSource.Parse(
            Source.Replace("100000418 100000419","100000418 100000418",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardNativeSource.Parse(
            Source.Replace("100000002 15 40 10313056 3 100000176 25 40 10313057 1","100000002 40 15 10313056 3",StringComparison.Ordinal),Hash));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardNativeSource.Parse(
            Source.Replace("10316979 0 0 10000 0 1","10316979 0 0 10000 0",StringComparison.Ordinal),Hash));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var snapshot=LocalDungeonSpecialRewardNativeSource.Parse(
            resources.ReadText("etc/dungeonspecialreward.etc",1024*1024),
            resources.Probe("etc/dungeonspecialreward.etc").Sha256);
        Check.True(snapshot.DungeonRewards.Length>0);
        Check.True(snapshot.DungeonBlocks.Length>0);
        Check.True(snapshot.AccountRewards.Length>=3);
        Check.True(snapshot.AdventureRewards.Any(row=>row.Dungeon==100000002&&row.Item==10313056));
        Check.True(snapshot.AdventureRewards.Any(row=>row.Dungeon==100000176&&row.Item==10313057));
        Check.True(snapshot.AdventureRewards.Any(row=>row.Dungeon==100000177&&row.Item==10313057));
        Check.True(snapshot.AccountRewards.SelectMany(row=>row.Rewards).Any(row=>row.Item==10316980));
        return Task.CompletedTask;
    }
}
