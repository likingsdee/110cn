using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalGuildCargoModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{247,248,249,261})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),
                opcode is 247 or 248?LocalSessionProjectionGate.Serialize(new Handler()):new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var r=LocalGuildCargoPackets.Read(packet.Opcode,packet.Body);
            var request=new LocalGuildCargoCommand(r.Opcode,r.List,r.SourceSlot,r.TemplateId,r.Count,r.DestinationSlot,r.DestinationTemplateId,packet.Sequence,
                context.NativeRequestPosition,context.NativeRequestIsNew);
            var result=await context.Session.SubmitAsync(request,token);
            var outcome=result.Outcome as LocalGuildCargoOutcome??throw new ProtocolException("Guild cargo owner omitted its result");
            if(outcome.Result==LocalGuildCargoStatus.LeaseLost)throw new ProtocolException("Guild cargo account lease lost");
            byte[] Snapshot(bool ack)=>LocalGuildCargoPackets.Snapshot(outcome.Cargo!.Capacity,
                outcome.Cargo.Items.Select(LocalAssetsModule.ItemView).ToArray(),ack,context.Client110Bridge);
            if(outcome.Result==LocalGuildCargoStatus.Read)await Send(1,261,Snapshot(true));
            else if(outcome.Result is LocalGuildCargoStatus.Changed or LocalGuildCargoStatus.Replayed)
            {
                byte[] ack=packet.Opcode switch
                {
                    247=>LocalGuildCargoPackets.PushAccepted(r),
                    248=>LocalGuildCargoPackets.PopAccepted(r,outcome.DestinationSlot),
                    249=>LocalGuildCargoPackets.MoveAccepted(r),
                    _=>throw new ProtocolException("Unsupported committed guild cargo command")
                };
                await Send(1,packet.Opcode,ack);
                await Send(0,237,Snapshot(false));
                if(packet.Opcode!=249)await Send(0,13,context.Client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(outcome.Assets!):LocalAssetsModule.BagPacket(outcome.Assets!));
            }
            else
            {
                await Send(1,packet.Opcode,LocalGuildCargoPackets.Rejected());
                if(outcome.Cargo is not null)await Send(0,237,Snapshot(false));
            }
            await context.RecordResultAsync("LocalGuildCargo"+outcome.Result,$"opcode={packet.Opcode}; guild={outcome.Cargo?.GuildId}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalGuildCargo"+outcome.Result,outcome.Reason);
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        }
    }
}
