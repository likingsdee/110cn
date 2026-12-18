using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalPartyDungeonResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party dungeon PVF capacity preserves solo limits and refuses ambiguous multiplayer grants",Capacity);
    }
    private static Task Capacity()
    {
        const string dungeon="""
            [basis level]
            1
            [minimum required level]
            1
            [maze info]
            [size]
            1 1
            [greed]
            `A`
            [start map]
            0 0
            [/start map]
            [boss map]
            0 0
            [/boss map]
            [map specification]
            `boss` 0 0 100
            [/map specification]
            """;
        byte Parse(string limit)=>LocalDungeonCatalog.ParseDefinition(3,limit+dungeon,_=>"",_=>true)!.MaximumPartyMembers;
        Check.Equal((byte)4,Parse(""));
        foreach(byte maximum in new byte[]{1,2,3,4})Check.Equal(maximum,Parse($"[limit party count]\n{maximum}\n"));
        foreach(string invalid in new[]{"0","5","-1","2 4","invalid"})
            Check.Equal((byte)0,Parse($"[limit party count]\n{invalid}\n"));
        return Task.CompletedTask;
    }
}
