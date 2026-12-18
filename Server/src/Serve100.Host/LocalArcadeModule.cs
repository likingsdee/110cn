using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalArcadeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        foreach(ushort opcode in new ushort[]{LocalArcadePackets.CreateOpcode,LocalArcadePackets.SeatOpcode,LocalArcadePackets.RoundOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            switch(packet.Opcode)
            {
                case LocalArcadePackets.CreateOpcode:
                    var create=LocalArcadePackets.ReadCreate(packet.Body);
                    command=new LocalArcadeCreateCommand(create.Kind==1?(byte)0:create.Difficulty==0?byte.MaxValue:(byte)(create.Difficulty-1),
                        create.Supported,packet.Body.ToImmutableArray()){Kind=create.Kind};break;
                case LocalArcadePackets.SeatOpcode:
                    var seat=LocalArcadePackets.ReadSeat(packet.Body);command=new LocalArcadeLeaveCommand(seat.Seat,seat.State);break;
                case LocalArcadePackets.RoundOpcode:
                    var report=LocalArcadePackets.ReadRound(packet.Body);
                    command=new LocalArcadeRoundCommand(report.Phase,report.Opponent,report.TotalRounds,report.Round,report.Elapsed,
                        report.Opaque,report.Won,report.AttackMetric,report.Metric);break;
                default:throw new ProtocolException("Unregistered Arcade request");
            }
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalArcadeOutcome??throw new ProtocolException("Arcade owner returned an unexpected result");
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(packet.Opcode==LocalArcadePackets.CreateOpcode)
                packets.Add((1,packet.Opcode,outcome.Result is LocalArcadeStatus.Created or LocalArcadeStatus.CreateReplay
                    ?LocalArcadePackets.Created():LocalArcadePackets.Rejected()));
            if(outcome.Result==LocalArcadeStatus.Created)
            {
                var run=outcome.Run!;
                packets.Add((0,LocalArcadePackets.RoomsOpcode,LocalArcadePackets.Room(run.RoomId,run.CharacterId,run.Map,run.Mode)));
                // Replace current room first; the native delete path does not
                // clear a current-room pointer and must never run before this.
                if(outcome.ReplacedRoom is {} previous)
                    packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.RemoveRoom(previous.RoomId,previous.Map,previous.Mode)));
            }
            else if(outcome.Result is LocalArcadeStatus.Left or LocalArcadeStatus.LeaveReplay)
            {
                var run=outcome.Run!;
                // Reset the native finished-battle state before dropping its
                // room/seat. N43 alone leaves state6 and a freed result cache.
                if(outcome.Result==LocalArcadeStatus.Left)
                    packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.ReturnToWait(run.RoomId,run.Map,run.Mode)));
                packets.Add((0,LocalArcadePackets.SeatsChangedOpcode,LocalArcadePackets.Leave(run.RoomId,run.Mode)));
                packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.RemoveRoom(run.RoomId,run.Map,run.Mode)));
                // WAIT is still a PvP room scene. Return to the admitted channel
                // position explicitly after the room has been detached.
                var position=outcome.ReturnPosition??throw new ProtocolException("Arcade lobby return position is absent");
                var actor=LocalEntryModule.View(outcome.Account.Selected!) with
                {Town=checked((byte)position.Town),Area=checked((byte)position.Area),X=position.X,Y=position.Y,
                    Direction=position.Direction,AreaState=0};
                packets.Add((0,LocalEntryPackets.AreaOpcode,context.Client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor)));
                packets.Add((0,LocalEntryPackets.TownOpcode,context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor)));
            }
            // C1279 and C52 have no confirmed ACK consumer. Their state changes
            // are in this owner; only the native room notifications drive leave.
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalArcade"+outcome.Result,
                $"room={outcome.Run?.RoomId}; completed={outcome.Run?.CompletedRounds}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalArcade"+outcome.Result,outcome.Reason);
        }
    }
}
