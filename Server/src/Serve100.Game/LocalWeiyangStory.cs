namespace Serve100.Game;

// Quest8720 ends in movie400000065 destroying its generated Qiongqi actor.
// Loading the empty base stage is not dungeon completion.
public static class LocalWeiyangStory
{
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:400000186,MazeIndex:0,Difficulty:1,BossX:6,BossY:1}
            &&definition.QuestConnections.SetEquals([8720])
            &&room is {MapId:400000709,X:6,Y:1,Monsters.Length:0,Companions.Length:0}
            &&room.CinematicLayer is {MapId:400000708,X:6,Y:1,Monsters.Length:1,Companions.Length:0} layer
            &&layer.Monsters[0] is {Code:407000676,Level:95,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null};
    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&Layer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    public static bool TerminalRoom(LocalDungeonState run)=>run.Room is {} room&&Layer(run.Definition,room)
        &&run.InitializedLayers.Contains((room.X,room.Y))&&(run.InCinematicLayer||run.DungeonCleared);
    public static LocalDungeonRoom Room(LocalDungeonState run)=>TerminalRoom(run)?run.Room!.CinematicLayer!:LocalWisdomStory.Room(run);
    public static void RequireTerminal(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonCinematicDestroyRule rule)
    {
        // Earlier rooms have their own frozen movie removals (for example
        // movie400000066's fleeing monsters); only the final layer owns this gate.
        if(run.Definition?.Id!=400000186||room.MapId!=400000708)return;
        if(!Loaded(run)||room!=run.Room!.CinematicLayer||rule is not {Index:0,Movie:400000065,TriggerIndex:null})
            throw new InvalidDataException("Weiyang story completion requires its loaded final movie actor");
    }
}

public static class LocalDungeonStoryLayers
{
    public static LocalDungeonRoom Room(LocalDungeonState run)=>LocalAventusStory.Loaded(run)?LocalAventusStory.Room(run):LocalWeiyangStory.Room(run);
    public static IEnumerable<LocalDungeonRoom> CombatRooms(LocalDungeonDefinition definition)
        =>LocalWisdomStory.CombatRooms(definition).SelectMany(room=>LocalAventusStory.Layer(definition,room)||LocalWeiyangStory.Layer(definition,room)||LocalStormLaneStory.Layer(definition,room)||LocalSkyTowerOpeningStory.Layer(definition,room)||LocalSkyTowerFinaleStory.Layer(definition,room)
            ?new[]{room,room.CinematicLayer!}:new[]{room});
}
