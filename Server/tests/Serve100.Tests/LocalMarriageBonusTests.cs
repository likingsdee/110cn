using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalMarriageBonusTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Marriage picks complete highest ring and room tiers independently and rejects malformed tables",Tiers);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF supplies all ten diamond-ring effects and seven fully decorated room effects",Actual);
    }

    private static Task Tiers()
    {
        string ring="[wedding ring buff]\n0 1 `a` 99 3 1 `b` -2\n[/wedding ring buff]";
        string room="[couple room buff]\n10 1 `x` 1 1200 2 `x` 5 `y` 4\n[/couple room buff]";
        var result=LocalMarriageResources.Parse(ring,room);
        Check.Equal((byte)3,result.RingLevel);Check.Equal(1200u,result.RoomScore);
        Check.Equal(1,result.RingEffects.Count);Check.Equal(-2,result.RingEffects["b"]);
        Check.Equal(5,result.RoomEffects["x"]);Check.Equal(4,result.RoomEffects["y"]);
        foreach(string bad in new[]{ring.Replace("3 1","0 1"),ring.Replace("3 1","256 1"),ring.Replace("3 1","3 2"),
            ring.Replace("3 1 `b` -2","3 2 `a` 2 `a` 4"),ring.Replace("`b`","unquoted"),""})
            Check.Throws<InvalidDataException>(()=>LocalMarriageResources.Parse(bad,room));
        Check.Throws<InvalidDataException>(()=>LocalMarriageResources.Parse(ring,room.Replace("10 1","0 1")));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var provider=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var bonus=LocalMarriageResources.Read(provider);
        Check.Equal((byte)5,bonus.RingLevel);Check.Equal(1000u,bonus.RoomScore);
        var ring=new Dictionary<string,int>{{"physical defense",10},{"magical defense",10},{"physical attack",15},{"magical attack",15},
            {"hit recovery",200},{"move speed",20},{"physical critical hit rate",2},{"magical critical hit rate",2},{"attack speed",20},{"cast speed",20}};
        var room=new Dictionary<string,int>{{"hp max",200},{"mp max",200},{"village moving speed",10},{"all elemental attack",8},
            {"equipment physical attack",10},{"equipment magical attack",10},{"separate attack",20}};
        Check.Equal(ring.Count,bonus.RingEffects.Count);Check.Equal(room.Count,bonus.RoomEffects.Count);
        foreach(var (stat,value) in ring)Check.Equal(value,bonus.RingEffects[stat]);
        foreach(var (stat,value) in room)Check.Equal(value,bonus.RoomEffects[stat]);
        return Task.CompletedTask;
    }
}
