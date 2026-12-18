using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGoldExpansionModule
{
    public static KeyValuePair<RouteKey,IFrameHandler> WithState(KeyValuePair<RouteKey,IFrameHandler> route)
        =>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
            ?new(route.Key,new StateHandler(route.Value)):route;
    private sealed class StateHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(before is {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                && after is {Selected:{} character}
                &&LocalAssetsModule.IsInitialInventoryProjection(result,after,context.Session.Snapshot.Get<LocalChannelState>())
                && before.OwnerGuid==after.OwnerGuid && before.Epoch==after.Epoch && prior.Id==character.Id)
            {
                LocalGoldExpansionRules.Validate(character.Gameplay.GoldExpansion);
                // Always send zero too: the native field is global and survives a character switch.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalGoldExpansionPackets.StateOpcode,
                    packet.Sequence,LocalGoldExpansionPackets.State(character.Gameplay.GoldExpansion)),token);
            }
            return result;
        }
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalGoldExpansionPackets.Opcode),new Handler());
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalGoldExpansionPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalGoldExpansionCommand(packet.Sequence,request.Stage),token);
            var outcome=result.Outcome as LocalCommerceOutcome??throw new ProtocolException("Gold expansion returned an unexpected result");
            await context.RecordResultAsync("LocalGoldExpansion"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,RequestedStage=request.Stage,Stage=outcome.Account.Selected?.Gameplay.GoldExpansion,
                    Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalCommerceStatus.LeaseLost)throw new ProtocolException("Gold expansion owner lease lost");
            byte stage=outcome.Account.Selected?.Gameplay.GoldExpansion??0;
            bool success=outcome.Result is LocalCommerceStatus.GoldExpanded or LocalCommerceStatus.Replayed;
            var reply=success?LocalGoldExpansionPackets.Accepted(stage):LocalGoldExpansionPackets.Rejected(stage,outcome.Error);
            var bag=success?LocalAssetsModule.BagPacket(outcome.Assets!):null;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalGoldExpansionPackets.Opcode,packet.Sequence,reply),token);
            if(bag is not null)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,bag),token);
            return new("LocalGoldExpansion"+outcome.Result,outcome.Reason);
        }
    }
}
