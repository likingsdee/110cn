using System.Text.Json;

namespace Serve100.Game;

// Quest12424: base boss -> movie12974 -> inner battle -> movie12975 ->
// base movie12976. The invincible companions survive until the last movie.
public static class LocalAventusStory
{
    public const uint Dungeon=100002484;
    public static bool Layer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:Dungeon,MazeIndex:0,BossX:0,BossY:0}&&definition.QuestConnections.SetEquals([12424])
            &&room is {MapId:100003323,X:0,Y:0,Monsters.Length:7,Companions.Length:0,MapAliases.Count:0}
            &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109012976,109012883,109012884,109012887,109012888,109013064,75099})
            &&room.Monsters.Select((m,i)=>Ordinary(m,definition.Client110RelaxedStory)&&m.Type==(i is 0 or 6?3:0)&&m.Dummy==(i==6)&&m.BlocksRoom==(i<5)).All(valid=>valid)
            &&room.CinematicLayer is {MapId:100003348,X:0,Y:0,Monsters.Length:2,Companions.Length:0,MapAliases.Count:0,CinematicLayer:null} layer
            &&layer.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{109013004,75099})
            &&Ordinary(layer.Monsters[0],definition.Client110RelaxedStory)&&layer.Monsters[0] is {Type:0,Dummy:false,BlocksRoom:true}
            &&Ordinary(layer.Monsters[1],definition.Client110RelaxedStory)&&(definition.Client110RelaxedStory
                ?layer.Monsters[1].Type is 0 or 3
                :layer.Monsters[1] is {Type:0,Dummy:false,BlocksRoom:true});
    private static bool Ordinary(LocalDungeonMonster monster,bool relaxed110=false)
        =>(relaxed110?monster.Level>0:monster.Level==100)&&monster is {AiScriptIndex:null,NativeSpawnIndex:null,HellPhase:0,WatcherIntruder:false};
    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&Layer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    public static LocalDungeonRoom Room(LocalDungeonState run)=>Loaded(run)?run.Room!.CinematicLayer!:run.Room??run.Definition!.Start;
    public static bool BattleEnded(LocalDungeonState run)=>run.Room is {} room&&Layer(run.Definition,room)
        &&(!run.InCinematicLayer||Loaded(run))&&run.DeadActors.Contains(LocalDungeonNavigation.ActorBase(run with {Room=Room(run)}));
    public static bool Returned(LocalDungeonState run)=>!run.InCinematicLayer&&run.Room is {} room
        &&Layer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    public static void RequireBattleDeath(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room)
    {
        ushort actor=LocalDungeonNavigation.ActorBase(run with {Room=room});
        LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor,false);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)].Input);
        if(input is not {Source:LocalDungeonCombatRules.Source,Version:LocalDungeonCombatRules.Version or LocalDungeonCombatRules.CompanionVersion,ScriptTerminal:null,CleanupBossActor:0})
            throw new InvalidDataException("Aventus movie requires its permanent real battle death");
    }
    public static bool LateProxyRemoval(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonDeathCommand report)
    {
        if(!run.Current(account)||!assets.Current(account)||run.Room is not {} room||!Layer(run.Definition,room)
            ||!run.InCinematicLayer&&run.Phase!=LocalDungeonPhase.Loading
            ||report.ActorKey!=LocalDungeonNavigation.ActorBase(run)+5||!LocalDungeonCinematicDestroy.Matches(report))return false;
        try{RequireBattleDeath(account,assets,run,room);return true;}
        catch(InvalidDataException){return false;}
    }
    public static void RequireTerminal(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,LocalDungeonCinematicDestroyRule rule)
    {
        if(run.Definition?.Id!=Dungeon)return;
        if(!Returned(run)||room!=run.Room||rule is not {Index:1 or 2 or 3 or 4 or 6,Movie:12976,TriggerIndex:0})
            throw new InvalidDataException("Aventus final destruction requires the returned completed inner battle");
        RequireBattleDeath(account,assets,run,room.CinematicLayer!);
    }
}
