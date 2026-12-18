namespace Serve100.Game;

// Resource-owned permission. A clear mapping attributes the ending map to its
// committed base room; an entry mapping only permits the cinematic transition.
// Neither changes the native spawn order or authorizes a monster death.
public sealed record LocalDungeonCinematicClearProof(uint MapId,uint Movie,string Hash);

public static class LocalDungeonCinematicClear
{
    private static bool Matches(LocalDungeonRoom room,LocalDungeonCinematicClearProof? proof)
        =>proof is {MapId:>0,Hash.Length:64}&&proof.Hash.All(Uri.IsHexDigit)
            &&room.CinematicLayer is {} layer&&proof.MapId==layer.MapId
            &&layer.X==room.X&&layer.Y==room.Y&&layer.MapId!=room.MapId;
    public static bool Mapped(LocalDungeonRoom room)=>Matches(room,room.CinematicClear);
    public static bool ScriptedEntry(LocalDungeonRoom room)=>Matches(room,room.CinematicEntry)&&room.CinematicEntry!.Movie!=0;
    // A late C117 still identifies the actual defeated boss while the client
    // displays its ending movie. Keep settlement and pending identity on that
    // same committed room, without changing cinematic actor dispatch.
    public static LocalDungeonRoom SettlementRoom(LocalDungeonState run)
        =>run.Room is {} room&&Mapped(room)?room:LocalDungeonStoryLayers.Room(run);

    // CombatRooms must still expose every actor. Quest clear evidence instead
    // has one canonical owner: never demand a second death from movie scenery.
    public static IEnumerable<LocalDungeonRoom> EvidenceRooms(LocalDungeonDefinition definition)
    {
        var mapped=definition.Rooms.Where(Mapped).ToArray();
        return LocalDungeonStoryLayers.CombatRooms(definition).Where(room=>!mapped.Any(baseRoom=>
            baseRoom.X==room.X&&baseRoom.Y==room.Y&&baseRoom.CinematicLayer!.MapId==room.MapId));
    }
}
