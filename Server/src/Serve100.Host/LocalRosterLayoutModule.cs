using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalRosterLayoutModule
{
    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var request=LocalRosterLayoutPackets.Read(packet.Body);
        var result=await context.Session.SubmitAsync(new LocalRosterLayoutCommand(request.Mode,request.Direction,
            request.SourceArea,request.SourceIndex,request.DestinationArea,request.DestinationIndex),token);
        var outcome=result.Outcome as LocalRosterLayoutOutcome??throw new ProtocolException("Roster layout owner omitted its result");
        if(outcome.Result==LocalRosterLayoutStatus.LeaseLost)throw new ProtocolException("Roster layout owner was retired");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalRosterLayoutPackets.Opcode,packet.Sequence,
            outcome.Result==LocalRosterLayoutStatus.Saved?LocalRosterLayoutPackets.Accepted():LocalRosterLayoutPackets.Rejected()),token);
        // Native drag has already updated its queues while retaining the original
        // N2 row indices. A new N2 here could remap an already queued drag or C4.
        return new("LocalRosterLayout"+outcome.Result,outcome.Reason);
    }
}
