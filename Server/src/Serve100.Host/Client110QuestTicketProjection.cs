using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client110QuestTicketProjection
{
    internal static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalQuestCatalog quests,
        Func<uint,LocalQuestTicketDefinition?> lookup)
        =>routes.Select(r=>r.Key.Transport==TransportKind.Game&&r.Key.Direction==PacketDirection.ClientToServer
            ?new KeyValuePair<RouteKey,IFrameHandler>(r.Key,Wrap(r.Value,quests,lookup)):r);

    internal static IFrameHandler Wrap(IFrameHandler inner,ILocalQuestCatalog quests,
        Func<uint,LocalQuestTicketDefinition?> lookup)=>new Handler(inner,quests,lookup);

    private sealed class Handler(IFrameHandler inner,ILocalQuestCatalog quests,
        Func<uint,LocalQuestTicketDefinition?> lookup):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot;
            var result=await inner.HandleAsync(packet,context with {PreparedQuestTicket=lookup},token);
            var after=context.Session.Snapshot;
            if(!context.Client110Bridge||!after.Active||ReferenceEquals(before,after)
                ||before.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} oldCharacter} oldAccount
                ||after.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} account
                ||oldAccount.OwnerGuid!=context.Session.Id||account.OwnerGuid!=oldAccount.OwnerGuid
                ||account.Epoch!=oldAccount.Epoch||character.Id!=oldCharacter.Id
                ||before.Get<LocalAssetsSnapshot>() is not {} oldAssets
                ||after.Get<LocalAssetsSnapshot>() is not {} assets
                ||oldAssets.Owner!=oldAccount.OwnerGuid||oldAssets.Epoch!=oldAccount.Epoch||oldAssets.CharacterId!=oldCharacter.Id
                ||assets.Owner!=account.OwnerGuid||assets.Epoch!=account.Epoch||assets.CharacterId!=character.Id)
                return result;
            var channel=after.Get<LocalChannelState>();
            var townScene=LocalChannelTownScene.CaptureTown(after,context.Session.Id,account);
            if(channel is {Ready:false} or {PendingPlacement:true}
                ||channel is {Kind:not LocalChannelKind.Town}&&townScene is null
                ||!LocalAssetsRules.CanMove(account,after.Get<LocalDungeonState>(),after.Get<LocalTownRecovery>(),townScene))
                return result;

            // Position/heartbeat changes do not require scanning the inventory.
            if(oldAssets.Items==assets.Items&&oldAssets.BagExpansion==assets.BagExpansion&&character.Level==oldCharacter.Level
                &&character.Job==oldCharacter.Job&&character.Gameplay.Initialized==oldCharacter.Gameplay.Initialized
                &&character.Gameplay.Progression.GrowType==oldCharacter.Gameplay.Progression.GrowType
                &&ReferenceEquals(character.Gameplay.QuestTicketCooldowns,oldCharacter.Gameplay.QuestTicketCooldowns)
                &&ReferenceEquals(character.Gameplay.Quests,oldCharacter.Gameplay.Quests))return result;
            if(quests is not ILocalQuestTicketCatalog tickets)return result;
            var previous=LocalQuestTicketRules.ItemCandidates(oldCharacter,tickets,oldAssets,lookup).Order().ToArray();
            var current=LocalQuestTicketRules.ItemCandidates(character,tickets,assets,lookup).Order().ToArray();
            if(previous.SequenceEqual(current))return result;

            // Runs after the owner's committed N13/N14 delivery. N21 is an eligibility
            // projection only; the ordinary accept and coupon owners still revalidate.
            var available=Client110QuestsCommerceModule.BuildAvailableQuestIds(character,quests,assets,lookup);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                Client110QuestPackets.AvailableQuestsOpcode,packet.Sequence,
                Client110QuestPackets.AvailableQuests(character.Level,available)),token);
            return result;
        }
    }
}
