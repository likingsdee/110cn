namespace Serve100.Game;

// Quest12171 changes the middle room into a second battle scene. Its five
// actors are distinct from the five actors already killed in the base room.
public static class LocalStormLaneStory
{
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000196,MazeIndex:0,Difficulty:0}
            &&definition.QuestConnections.SetEquals([12171])
            &&room is {MapId:100000487,X:1,Y:0,Monsters.Length:5,Companions.Length:0,MapAliases.Count:0}
            &&room.Monsters.All(monster=>Ordinary(monster,210))
            &&room.CinematicLayer is {MapId:100000488,X:1,Y:0,Monsters.Length:5,Companions.Length:0,
                MapAliases.Count:0,CinematicLayer:null} layer
            &&layer.Gates==room.Gates&&layer.Monsters.All(monster=>Ordinary(monster,1088));
    private static bool Ordinary(LocalDungeonMonster monster,uint code)
        =>monster.Code==code&&monster is {Level:135,Type:0,BlocksRoom:true,Dummy:false,
            AiScriptIndex:null,NativeSpawnIndex:null,HellPhase:0,WatcherIntruder:false};
    public static LocalDungeonRoom Destination(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is {Id:100000196,MazeIndex:0}&&run.Definition.QuestConnections.SetEquals([12171])
            &&room is {MapId:100000548,X:2,Y:0}
            &&(!run.InitializedLayers.Contains((1,0))||!run.ClearedRooms.Contains((1,0))))
            throw new InvalidDataException("Storm Lane story boss requires the completed middle battle layer");
        return Layer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y))?room.CinematicLayer!:room;
    }
    public static void RequireBaseDeaths(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room)
    {
        if(!Layer(run.Definition,room)||run.Room!=room||run.InCinematicLayer
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!run.ClearedRooms.Contains((room.X,room.Y)))
            throw new InvalidDataException("Storm Lane story layer requires its loaded cleared base room");
        ushort first=LocalDungeonNavigation.ActorBase(run);
        for(int index=0;index<room.Monsters.Length;index++)
            if(room.Monsters[index].BlocksRoom)
                LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,checked((ushort)(first+index)));
    }
}
