using Serve100.Protocol;

namespace Serve100.Host;

// Names identify the module responsible for each action. QuestTicket also owns
// the historical unknown-action fallback; Game still decides qualification.
public enum LocalItemActionOwner
{
    Communicator, QuestTicket, FatigueItem, AvatarConversion, Mileage, EpicDesign,
    Level100Capsule, DamageFont, PetSkin, Background, BattlePassExperienceItem, WatcherGaugeBox,
    RuneReconfiguration
}

public static class LocalItemActionModule
{
    // The only C507 action-to-module map. Modules register owners, not another
    // copy of these numeric action selectors.
    private static LocalItemActionOwner Owner(uint action)=>action switch
    {
        58=>LocalItemActionOwner.FatigueItem, // LocalFatigueItemModule
        65=>LocalItemActionOwner.AvatarConversion, // LocalAvatarConversionModule
        72=>LocalItemActionOwner.Mileage, // LocalMileageModule
        136=>LocalItemActionOwner.EpicDesign, // LocalEpicDesignModule
        180=>LocalItemActionOwner.RuneReconfiguration, // LocalRuneReconfigurationModule
        193=>LocalItemActionOwner.Level100Capsule, // LocalLevel100CapsuleModule
        203=>LocalItemActionOwner.DamageFont, // LocalDamageFontModule
        230=>LocalItemActionOwner.PetSkin, // LocalAuraSkinModule
        239=>LocalItemActionOwner.Communicator, // LocalCommunicatorModule
        242=>LocalItemActionOwner.Background, // LocalBackgroundModule
        245=>LocalItemActionOwner.BattlePassExperienceItem, // LocalBattlePassModule
        294=>LocalItemActionOwner.WatcherGaugeBox, // LocalWatcherGaugeBoxModule
        _=>LocalItemActionOwner.QuestTicket // LocalQuestTicketModule
    };

    public static IFrameHandler Register(IFrameHandler fallback,LocalItemActionOwner owner,IFrameHandler handler)
    {
        var current=fallback as DispatchHandler;
        var actions=current is null?new Dictionary<LocalItemActionOwner,IFrameHandler>():new(current.Actions);
        if(!actions.TryAdd(owner,handler))throw new InvalidOperationException($"Duplicate C507 action owner: {owner}");
        return new DispatchHandler(actions,current?.Fallback??fallback);
    }

    // Distribute middleware over the actions registered at this point. An action
    // added later keeps its original outer scope, while earlier actions keep the
    // same gates, context adapters and before/after response projections.
    public static IFrameHandler Wrap(IFrameHandler handler,Func<IFrameHandler,IFrameHandler> wrap)
        =>handler is DispatchHandler current
            ?new DispatchHandler(current.Actions.ToDictionary(pair=>pair.Key,pair=>wrap(pair.Value)),wrap(current.Fallback))
            :wrap(handler);

    internal static LocalQuestTicketDto Request(RouteContext context)
        =>context.ItemAction??throw new InvalidOperationException("C507 action was not dispatched");

    private sealed class DispatchHandler(Dictionary<LocalItemActionOwner,IFrameHandler> actions,IFrameHandler fallback):IFrameHandler
    {
        public IReadOnlyDictionary<LocalItemActionOwner,IFrameHandler> Actions=>actions;
        public IFrameHandler Fallback=>fallback;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalQuestTicketPackets.Read(packet.Body);
            var owner=Owner(request.Action);
            // A partially assembled stack historically lets quest tickets reject
            // every non-communicator action, including an absent specialist.
            var unregistered=owner==LocalItemActionOwner.Communicator?fallback
                :actions.GetValueOrDefault(LocalItemActionOwner.QuestTicket,fallback);
            var target=actions.GetValueOrDefault(owner,unregistered);
            return target.HandleAsync(packet,context with {ItemAction=request},token);
        }
    }
}
