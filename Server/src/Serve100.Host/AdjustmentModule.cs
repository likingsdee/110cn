using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class AdjustmentModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(bool explicitlyEnabled)
    {
        if(!explicitlyEnabled)yield break;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,AdjustmentPackets.Class,AdjustmentPackets.RequestOpcode),new Handler());
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=AdjustmentPackets.ReadRequest(packet.Body);
            var result=await context.Session.SubmitAsync(new AdjustmentCommand(dto.CounterId,dto.RequestId,dto.ExpectedRevision,dto.Delta),token);
            var outcome=result.Outcome as AdjustmentOutcome ?? throw new InvalidOperationException("Test adjustment executor is not configured");
            var reply=new AdjustmentReply(dto.CounterId,dto.RequestId,(byte)outcome.Status,outcome.Counter.Value,(ulong)outcome.Counter.Revision,
                outcome.Adjustment.TotalApplied,outcome.Adjustment.Operations);
            byte[] raw=PacketCodec.EncodeGame(PacketDirection.ServerToClient,AdjustmentPackets.Class,AdjustmentPackets.ReplyOpcode,packet.Sequence,AdjustmentPackets.WriteReply(reply));
            string detail=$"TEST_ONLY counter={dto.CounterId} request={dto.RequestId} value={reply.Value} revision={reply.Revision} adjustment={reply.TotalApplied} operations={reply.Operations} phase={outcome.FailurePhase ?? "None"}";
            await context.RecordResultAsync("TestAdjustment"+outcome.Status,detail);await context.SendAsync(raw,token);
            return new("TestAdjustmentReplyQueued",detail);
        }
    }
}
