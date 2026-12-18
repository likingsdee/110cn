namespace Serve100.Game;

// Quest12320's movie removes its base actor and changes into a real boss fight.
// Base and battle deaths must keep separate identities and quest progress.
public static class LocalSkyTowerFinaleStory
{
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000336,MazeIndex:5,BossX:2,BossY:0}&&definition.QuestConnections.SetEquals([12320])
            &&room is {MapId:100001309,X:2,Y:0,Monsters.Length:3,Companions.Length:0,MapAliases.Count:0}
            &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109011616,109011650,109011611})
            &&room.Monsters.Select((m,i)=>m.Type==0&&Ordinary(m)&&m.BlocksRoom==(i==2)).All(valid=>valid)
            &&room.CinematicLayer is {MapId:100001310,X:2,Y:0,Monsters.Length:5,Companions.Length:0,
                MapAliases.Count:0,CinematicLayer:null} layer&&layer.Gates==room.Gates
            &&layer.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109011172,109011304,109011306,109011170,109011607})
            &&layer.Monsters.Select((m,i)=>Ordinary(m)&&m.BlocksRoom&&m.Type==(i==4?3:0)).All(valid=>valid);
    private static bool Ordinary(LocalDungeonMonster monster)
        =>monster is {Dummy:false,AiScriptIndex:null,NativeSpawnIndex:null,HellPhase:0,WatcherIntruder:false};
    public static LocalDungeonRoom Destination(LocalDungeonState run,LocalDungeonRoom target)
        =>Layer(run.Definition,target)&&run.InitializedLayers.Contains((target.X,target.Y))?target.CinematicLayer!:target;
}
