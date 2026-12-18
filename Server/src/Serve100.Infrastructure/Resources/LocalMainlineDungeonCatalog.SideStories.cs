using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class LocalMainlineDungeonCatalog
{
    private static void IncludeClient110SideStories(IReadOnlyDictionary<int,string> worlds,ILocalQuestCatalog quests,
        ISet<uint> destinations,ISet<ushort> connections)
    {
        foreach(var route in LocalDungeonSideStory.Routes)
        {
            if(!LocalDungeonSideStory.Matches(route,quests.Get(route.Quest))||!worlds.TryGetValue(route.Gate,out var world))
                continue;
            if(!LocalDungeonCatalog.ParseSkySelector(world,isClient110:true)
                .Any(row=>row.Dungeon==route.Dungeon&&row.Quest==route.Quest&&row.InProgress))
                continue;
            destinations.Add(route.Dungeon);
            connections.Add(route.Quest);
        }
    }

    internal bool IsClient110SideStoryDestination(int gate,uint dungeon,LocalQuestDefinition quest)
        =>LocalDungeonSideStory.Routes.Any(route=>route.Gate==gate&&route.Dungeon==dungeon
            &&LocalDungeonSideStory.Matches(route,quest)&&_questHashes.GetValueOrDefault(quest.Id)==quest.Hash
            &&_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==dungeon&&row.Quest==quest.Id&&row.InProgress)
            &&_dungeons.TryGetValue(dungeon,out var mazes)&&mazes.Any(maze=>LocalDungeonSideStory.Matches(route,maze)));

    private bool HasSideStoryCinematicSources(LocalDungeonDefinition definition)
    {
        var route=LocalDungeonSideStory.Routes.FirstOrDefault(route=>route.Dungeon==definition.Id
            &&definition.QuestConnections.Contains(route.Quest)&&LocalDungeonSideStory.Matches(route,_quests.Get(route.Quest)));
        if(route is null)return true;
        return LocalDungeonSideStory.Matches(route,definition)&&definition.Rooms.Any(room=>route.Quest==12372
            ?room.MapId==route.TargetMap&&room.CinematicDestroys is [{Index:0,Movie:13461}]
            :room.CinematicEntry?.MapId==route.TargetMap&&room.CinematicLayer is {CinematicDestroys:[{Index:2}]} layer
                &&layer.MapId==route.TargetMap);
    }
}
