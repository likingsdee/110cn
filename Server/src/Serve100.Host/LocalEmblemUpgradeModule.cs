using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEmblemUpgradeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalEmblemUpgradePackets.Opcode),new Handler());}
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalEmblemUpgradePackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalEmblemUpgradeCommand(packet.Sequence,request.TargetSlot,
                request.Socket,request.MaterialSlot,request.TicketSlot),token);
            var outcome=effect.Outcome as LocalEmblemUpgradeOutcome??throw new ProtocolException("Emblem upgrade owner omitted its result");
            if(outcome.Result==LocalEmblemUpgradeStatus.LeaseLost)throw new ProtocolException("Emblem upgrade account owner is retired");
            bool success=outcome.Result==LocalEmblemUpgradeStatus.Used&&outcome.Assets is not null;
            if(success)
            {
                // The native consumer refreshes the equipment row before acknowledging.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalAssetsModule.BagPacket(outcome.Assets!)),token);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalEmblemUpgradePackets.Opcode,
                packet.Sequence,success?LocalEmblemUpgradePackets.Accepted(outcome.TargetSlot):LocalEmblemUpgradePackets.Rejected()),token);
            await context.RecordResultAsync("LocalEmblemUpgrade"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.TargetSlot,request.Socket,request.MaterialSlot,request.TicketSlot,outcome.OldEmblem,outcome.NewEmblem,
                    outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEmblemUpgrade"+outcome.Result,outcome.Reason);
        }
    }
}
