namespace Serve100.Game;

// Read authorization uses the existing session queue and durable character fence.
public sealed record LocalCharacterInfoCommand : SessionCommand;
public static class LocalCharacterInfoRules
{
    public static bool Ready(SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        var run=snapshot.Get<LocalDungeonState>();
        if(!snapshot.Active||account?.Selected is null||channel is null||channel.Kind!=LocalChannelKind.Town&&!channel.Ready
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true||run?.Phase==LocalDungeonPhase.Loading)return false;
        if(account.Phase==LocalEntryPhase.TownReady)return true;
        if(account.Phase!=LocalEntryPhase.Selected||channel.PendingPlacement)return false;
        if(run is not {SharedPartyGeneration:var generation}||generation==Guid.Empty||run.Phase==LocalDungeonPhase.Idle)
            return LocalSpecialChannelRules.CanProjectAssets(account,channel);
        return run is {Phase:LocalDungeonPhase.Ready,Room:{} room}&&run.InitializedRooms.Contains((room.X,room.Y))
            &&run.CurrentSharedRoom(account,snapshot);
    }
}
