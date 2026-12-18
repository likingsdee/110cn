namespace Serve100.Game;

/// <summary>Negative native place5 forbids scene8; it is not a positive town permission.</summary>
public static class LocalNativeItemSceneRules
{
    public static LocalChannelTownScene? RequireOrdinaryTownOrClient110Lobby(CommandContext context,LocalAccountSnapshot account,ILocalTownRoutes? towns)
    {
        if(LocalChannelTownScene.CaptureTown(context,account) is {IsClient110Scene:true} lobby)return lobby;
        RequireOrdinaryTown(context,account,towns);
        return null;
    }

    public static void RequireOrdinaryTown(CommandContext context,LocalAccountSnapshot account,ILocalTownRoutes? towns)
    {
        var run=context.Snapshot.Get<LocalDungeonState>();
        var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} character
            ||context.Snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town}
            ||run is not null&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
            ||recovery is not null&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account)
            ||towns is null||!towns.AllowsPosition(character,LocalTownRules.Point(character)))
            throw new InvalidDataException("Native item place5 requires the completed ordinary town owner, excluding scene8 and pending activities");
        // Ordinary entry publishes N23/N24, then C35 completes TownReady. N24
        // leaves native scene8 intact, so phase alone cannot authorize this gate.
    }
}
