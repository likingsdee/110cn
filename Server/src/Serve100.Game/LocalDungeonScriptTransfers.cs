using System.Collections.Immutable;

namespace Serve100.Game;

// Exact, resource-bound story transfer. It leaves the source controller alive;
// it never manufactures a death, room clear, quest progress or combat reward.
public sealed record LocalDungeonScriptTransfer(byte X,byte Y,uint Map,string Hash,ImmutableArray<byte> RequiredDeaths);
public static class LocalDungeonScriptTransfers
{
    private static bool Bound(LocalDungeonState run,LocalDungeonRoom room)=>run.Definition is {Id:7123} d
        &&d.QuestConnections.Count>0&&room is {X:3,Y:0,MapId:57792,CinematicLayer.MapId:53663,ScriptTransfer:{X:3,Y:1,Map:53545} route}
        &&route.Hash.Length==64&&route.Hash.All(Uri.IsHexDigit)&&route.RequiredDeaths.SequenceEqual(new byte[]{0,1,3})
        &&room.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{65455,65456,63821,65455});
    public static void RequireEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ILocalQuestCatalog quests)
    {
        if(!Bound(run,room)||!run.Current(account)||!assets.Current(account)||run.InCinematicLayer
            ||run.Phase!=LocalDungeonPhase.Ready||!run.InitializedRooms.Contains((room.X,room.Y))
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||!run.Definition!.QuestConnections.Select(quests.Get).Any(q=>q is not null&&LocalQuestsRules.IsCurrentDungeonCandidate(character,q,quests)))
            throw new InvalidDataException("Script transit requires its current loaded quest owner");
        ushort first=LocalDungeonNavigation.ActorBase(run);
        foreach(byte index in room.ScriptTransfer!.RequiredDeaths)
        {
            ushort actor=checked((ushort)(first+index));
            if(!run.DeadActors.Contains(actor))throw new InvalidDataException("Script transit is awaiting committed scene deaths");
            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
        }
    }
    public static bool IsExit(LocalDungeonState run,LocalDungeonRoom room,byte x,byte y)=>Bound(run,room)
        &&run.InCinematicLayer&&run.Phase==LocalDungeonPhase.Ready&&run.InitializedLayers.Contains((room.X,room.Y))
        &&room.ScriptTransfer is {} route&&x==route.X&&y==route.Y;
    public static LocalDungeonRoom Destination(LocalDungeonState run,LocalDungeonRoom room,byte x,byte y)
    {
        if(!IsExit(run,room,x,y))throw new InvalidDataException("Script transit destination is not qualified");
        return run.Definition!.Rooms.SingleOrDefault(r=>r.X==x&&r.Y==y&&r.MapId==room.ScriptTransfer!.Map)
            ??throw new InvalidDataException("Script transit destination is absent");
    }
}
