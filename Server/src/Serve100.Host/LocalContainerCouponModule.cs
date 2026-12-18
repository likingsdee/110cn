using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalContainerCouponModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,400),new Handler(true));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,422),new Handler(false));
    }
    private sealed class Handler(bool cargo):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort slot=LocalContainerCouponPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalContainerCouponCommand(packet.Sequence,slot,cargo),token);
            var outcome=result.Outcome as LocalContainerCouponOutcome??throw new ProtocolException("Container coupon owner omitted its outcome");
            if(outcome.Result==LocalContainerCouponStatus.LeaseLost)throw new ProtocolException("Container coupon lease lost");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(cargo)bodies.Add((1,400,LocalContainerCouponPackets.CargoResult(outcome.Result is LocalContainerCouponStatus.Used or LocalContainerCouponStatus.Replay)));
            // No ACK422 consumer is registered in this matched client. The
            // existing N13 ordinary inventory owns its absolute capacity view.
            if(outcome.Assets is {} assets)
            {
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                if(cargo)bodies.Add((0,13,LocalAssetsModule.CargoPacket(assets,2)));
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalContainerCoupon"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new {slot,cargo,outcome.Reason,ClientUI="NOT_OBSERVED"}));
            return new("LocalContainerCoupon"+outcome.Result,outcome.Reason);
        }
    }
}
