namespace Serve100.Game;

// Quest12303's opening movie moves into a second battle at the same grid cell.
// Its four enemies use new actors after the eleven base placements.
public static class LocalSkyTowerOpeningStory
{
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000326,MazeIndex:0}&&definition.QuestConnections.SetEquals([12303])
            &&room is {MapId:100001120,X:0,Y:1,Monsters.Length:11,Companions.Length:0,MapAliases.Count:0}
            &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109011616,109011617,109011615,
                109011618,109011619,109011620,109011000,109011684,109011684,109011684,109011684})
            &&room.Monsters.Select((m,i)=>Ordinary(m)&&m.BlocksRoom==(i>=7)).All(valid=>valid)
            &&room.CinematicLayer is {MapId:100001121,X:0,Y:1,Monsters.Length:4,Companions.Length:0,
                MapAliases.Count:0,CinematicLayer:null} layer&&layer.Gates==room.Gates
            &&layer.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109011598,109011599,109011600,109011598})
            &&layer.Monsters.All(m=>Ordinary(m)&&m.BlocksRoom);
    private static bool Ordinary(LocalDungeonMonster monster)
        =>monster is {Type:0,Dummy:false,AiScriptIndex:null,NativeSpawnIndex:null,HellPhase:0,WatcherIntruder:false};
    public static LocalDungeonRoom Destination(LocalDungeonState run,LocalDungeonRoom target)
    {
        if(run.Room is {} source&&Layer(run.Definition,source))
            throw new InvalidDataException("Sky tower opening requires its completed battle layer before leaving");
        return Layer(run.Definition,target)&&run.InitializedLayers.Contains((target.X,target.Y))?target.CinematicLayer!:target;
    }
    public static void RequireBaseDeaths(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonRoom room)
    {
        if(!Layer(run.Definition,room)||run.Room!=room||run.InCinematicLayer
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!run.ClearedRooms.Contains((room.X,room.Y)))
            throw new InvalidDataException("Sky tower opening layer requires its loaded cleared base room");
        ushort first=LocalDungeonNavigation.ActorBase(run);
        for(int index=0;index<room.Monsters.Length;index++)
            if(room.Monsters[index].BlocksRoom)
                LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,checked((ushort)(first+index)));
    }
}
