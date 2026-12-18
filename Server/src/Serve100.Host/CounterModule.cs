using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class TestModuleOptions
{
    public bool CounterEnabled { get; set; }
    public bool SharedBoundaryEnabled { get; set; }
    public void Validate(ServerOptions server)
    {
        if(SharedBoundaryEnabled && !CounterEnabled)throw new InvalidOperationException("Shared boundary tests require the counter test module");
        if(CounterEnabled && (server.ChannelPort!=0 || server.GamePort!=0))
            throw new InvalidOperationException("Test counter requires independent OS-assigned loopback ports (ChannelPort=0, GamePort=0)");
    }
}
public static class CounterModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(bool explicitlyEnabled)
    {
        if(!explicitlyEnabled)yield break;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,CounterPackets.Class,CounterPackets.RequestOpcode),new CounterHandler());
    }
    private sealed class CounterHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            CounterRequest dto=CounterPackets.ReadRequest(packet.Body);
            var result=await context.Session.SubmitAsync(new CounterCommand(dto.CounterId,dto.Action,dto.RequestId,dto.ExpectedRevision,dto.Delta),token);
            CounterOutcome outcome=result.Outcome as CounterOutcome ?? throw new InvalidOperationException("Test counter executor is not configured");
            var reply=new CounterReply(dto.CounterId,dto.RequestId,(byte)outcome.Status,outcome.State.Value,(ulong)outcome.State.Revision);
            byte[] raw=PacketCodec.EncodeGame(PacketDirection.ServerToClient,CounterPackets.Class,CounterPackets.ReplyOpcode,packet.Sequence,CounterPackets.WriteReply(reply));
            string detail=$"TEST_ONLY counter={dto.CounterId} request={dto.RequestId} value={outcome.State.Value} revision={outcome.State.Revision} phase={outcome.FailurePhase ?? "None"}";
            await context.RecordResultAsync("TestCounter"+outcome.Status,detail);
            await context.SendAsync(raw,token);
            return new("TestCounterReplyQueued",detail);
        }
    }
}
