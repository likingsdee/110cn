using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCommunicatorModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        var handler=new Handler();
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),
            LocalItemActionModule.Register(handler,LocalItemActionOwner.Communicator,handler));
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalItemActionModule.Request(context);
            LocalCommunicatorPackets.Validate(dto);
            var result=await context.Session.SubmitAsync(new LocalCommunicatorCommand(dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1),token);
            var outcome=result.Outcome as LocalCommunicatorOutcome??throw new ProtocolException("Communicator returned an unexpected owner result");
            if(outcome.Result==LocalCommunicatorStatus.LeaseLost)throw new ProtocolException("Communicator account lease lost");
            bool success=outcome.Result is LocalCommunicatorStatus.Used or LocalCommunicatorStatus.Replay;
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>{(1,507,success?LocalCommunicatorPackets.Accepted(dto.Slot):LocalCommunicatorPackets.Rejected(dto.Slot))};
            if(success)
            {
                var actor=LocalEntryModule.View(outcome.Account.Selected!);
                packets.Add((0,23,LocalEntryPackets.Area(actor)));packets.Add((0,24,LocalEntryPackets.Town(actor)));
            }
            // Construct all frames before publishing. Real C35 owns actor, bag,
            // skills and quest restoration through the existing recovery barrier.
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalCommunicator"+outcome.Result,$"slot={dto.Slot}; revision={outcome.Account.Selected?.Revision}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalCommunicator"+outcome.Result,outcome.Reason);
        }
    }
}
