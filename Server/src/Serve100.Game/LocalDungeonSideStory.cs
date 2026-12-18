using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalDungeonSideStory
{
    public sealed record Route(int Gate,uint Dungeon,ushort Quest,ushort Previous,uint TargetMap);

    public static ImmutableArray<Route> Routes {get;}=
    [
        new(191,100000555,12372,12361,100002002),
        new(162,400001384,12431,12430,400004004),
        new(162,400001385,12432,12431,400004007)
    ];

    public static bool Matches(Route route,LocalQuestDefinition? quest)
        =>quest is {Client110Verified:true,Grade:"side",Kind:LocalQuestKind.ClearMap,Subtype:-1,
            MinimumLevel:100,Parent:0,UnsupportedReason:null,HasUnsupportedEligibility:false}
            &&quest.Id==route.Quest&&quest.Data.SequenceEqual([(int)route.TargetMap])&&quest.DestinationDungeons.IsEmpty
            &&quest.Required.Length==1&&quest.Required[0].SequenceEqual([route.Previous]);

    public static bool Matches(Route route,LocalDungeonDefinition definition)
        =>definition.Id==route.Dungeon&&definition.MazeIndex==0&&definition.QuestConnections.SetEquals([route.Quest])
            &&definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY
                &&(room.MapId==route.TargetMap||room.CinematicLayer?.MapId==route.TargetMap));
}
