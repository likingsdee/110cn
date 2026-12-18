using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalEquipmentDurabilityModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:48})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,48),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte slot=LocalEquipmentDurabilityPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalEquipmentDurabilityCommand(packet.Sequence,slot),token);
            var outcome=result.Outcome as LocalEquipmentDurabilityOutcome??throw new ProtocolException("Durability owner omitted result");
            if(outcome.Result==LocalEquipmentDurabilityStatus.LeaseLost)throw new ProtocolException("Durability owner is retired");
            if(outcome.Result==LocalEquipmentDurabilityStatus.Applied)
            {
                var rows=outcome.Assets??throw new ProtocolException("Durability omitted committed equipment");
                if(slot==LocalEquipmentDurabilityRules.CharmWearSlot)
                {
                    var charm=LocalEquipmentDurabilityRules.FindQuickSlotCharm(rows)
                        ??throw new ProtocolException("Durability omitted committed quick-slot charm");
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                        LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(charm)])),token);
                }
                else
                {
                    var row=LocalItemRules.All(rows).Single(item=>item.Location==3&&item.Slot==slot);
                    // There is no invented ACK48: send the absolute committed N14 core.
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
                        LocalAssetsPackets.OrdinaryWornUpdate(slot,LocalAssetsModule.ItemView(row))),token);
                }
            }
            await context.RecordResultAsync("LocalEquipmentDurability"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {slot,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEquipmentDurability"+outcome.Result,outcome.Reason);
        }
    }
}
