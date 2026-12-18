namespace Serve100.Game;

public enum LocalCommercePlacement { None, Town, Dungeon }

public static class LocalDungeonCommerceRules
{
    public const uint BakalFirstDungeon=100003149, BakalLastDungeon=100003165;
    public static bool IsBakalDungeon(uint id)=>id is >=BakalFirstDungeon and <=BakalLastDungeon;

    // Town commerce must not inherit the generic asset-move gate: a Ready run that
    // has no loaded room is still a town-side state after a return or selection,
    // while a Ready run with an initialized room belongs to the dungeon merchant.
    public static LocalCommercePlacement Placement(LocalAccountSnapshot account,LocalDungeonState? run,
        LocalTownRecovery? recovery,LocalChannelTownScene? townScene,LocalChannelState? channel)
    {
        if(account.Selected is null||recovery?.Current(account)==true)return LocalCommercePlacement.None;
        if(townScene is not null)return LocalCommercePlacement.Town;
        if(run is not null&&run.Current(account))
        {
            // The countdown coin is qualified separately by the commerce
            // executor. A dead dungeon character cannot use the town shop.
            if(run.Phase==LocalDungeonPhase.Loading||run.Phase==LocalDungeonPhase.Ready&&run.Death is not null)
                return LocalCommercePlacement.None;
            if(run.Phase==LocalDungeonPhase.Ready&&LoadedRoom(account,run,recovery) is not null)
                return LocalCommercePlacement.Dungeon;
            if(run.Phase is not (LocalDungeonPhase.Ready or LocalDungeonPhase.Selecting or LocalDungeonPhase.Idle))
                return LocalCommercePlacement.None;
        }
        if(account.Phase!=LocalEntryPhase.TownReady)return LocalCommercePlacement.None;
        if(channel is null||channel is {Kind:LocalChannelKind.Town,Ready:true,PendingPlacement:false})
            return LocalCommercePlacement.Town;
        return LocalCommercePlacement.None;
    }
    internal static LocalDungeonRoom? LoadedRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character || character.Gameplay.Progression.Hp==0
            || recovery?.Current(account)==true || run is null || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready
            || run.RunId==Guid.Empty || run.Death is not null || run.Definition is not {} definition
            || string.IsNullOrWhiteSpace(definition.ResourceHash) || run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y)))return null;
        if(run.InCinematicLayer)
            return ClearedBossCinematicLayer(run,definition,room)?room:null;
        return DeclaredOrBossCombatLayer(definition,room)?room:null;
    }
    // Delilah's resource says visible on dungeon clear. Town return coordinates
    // are deliberately retained during a run and cannot prove shop permission.
    public static LocalDungeonRoom? CurrentRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null)
    {
        if(account.Selected is not {} character || !LocalEntryRules.Owns(account,account.OwnerGuid)
            || recovery?.Current(account)==true || run is null || !run.Current(account)
            || run.Phase!=LocalDungeonPhase.Ready || run.RunId==Guid.Empty || !run.DungeonCleared
            || run.Death is not null || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0
            || run.Definition is not {} definition || LocalOculusCommerceRules.IsDungeon(run) || string.IsNullOrWhiteSpace(definition.ResourceHash)
            || run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y))
            || !run.ClearedRooms.Contains((room.X,room.Y)))return null;
        if(run.InCinematicLayer && !ClearedBossCinematicLayer(run,definition,room))return null;
        if(!DeclaredOrBossCombatLayer(definition,room) || !LocalDungeonCombatRules.RoomCleared(run,room))return null;
        return room;
    }
    private static bool DeclaredOrBossCombatLayer(LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        var declared=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y);
        if(declared==room)return true;
        return declared is not null && room.X==definition.BossX && room.Y==definition.BossY
            && declared.CinematicLayer==room;
    }
    private static bool ClearedBossCinematicLayer(LocalDungeonState run,LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        var declared=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y);
        return run.DungeonCleared && !LocalOculusCommerceRules.IsDungeon(run)
            && declared==room && room.X==definition.BossX && room.Y==definition.BossY
            && room.CinematicLayer is {} layer && layer.X==room.X && layer.Y==room.Y && run.Scene==layer
            && run.InitializedLayers.Contains((room.X,room.Y)) && run.ClearedRooms.Contains((room.X,room.Y))
            && LocalDungeonCombatRules.RoomCleared(run,room);
    }
}
