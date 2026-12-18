using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCargoTransportModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>>? prepare=null)
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalCargoTransportPackets.Opcode),new Handler(prepare));
    }
    private sealed class Handler(Action<IEnumerable<uint>>? prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalCargoTransportPackets.Read(packet.Body);
            if(prepare is not null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} held)
            {
                var ids=LocalItemRules.All(held).Where(row=>row.Location==0
                    &&(row.Slot==request.StoneSlot||row.Slot==request.EquipmentSlot)).Select(row=>row.Template.TemplateId).Distinct().ToArray();
                try{prepare(ids);}
                catch(Exception ex) when(ex is InvalidDataException or IOException)
                {
                    await context.RecordResultAsync("LocalCargoTransportPreparationRejected",ex.Message);
                    await Reply(LocalCargoTransportPackets.Rejected(7));
                    return new("LocalCargoTransportRejected",ex.Message);
                }
            }
            var effect=await context.Session.SubmitAsync(new LocalCargoTransportCommand(packet.Sequence,request.StoneSlot,
                request.EquipmentSlot,request.Creature,request.CharacterSlot){Mode=request.Mode},token);
            var result=effect.Outcome as LocalCargoTransportOutcome??throw new ProtocolException("Cargo transport owner omitted outcome");
            if(result.Result==LocalCargoTransportStatus.LeaseLost)throw new ProtocolException("Cargo transport owner is retired");
            bool success=result.Result is LocalCargoTransportStatus.Transferred or LocalCargoTransportStatus.Replay;
            // The native callback moves the existing list0 equipment object and updates the
            // stone itself. A pre-ACK inventory replacement invalidates those source pointers.
            // The native move safely ignores an already empty equipment source; the
            // remaining stone count is absolute. Only the current asset revision replays.
            if(success)
            {
                var replay=result.Replay??throw new ProtocolException("Cargo transport omitted committed result");
                await Reply(LocalCargoTransportPackets.Accepted(request.StoneSlot,request.EquipmentSlot,replay.Remaining,replay.DestinationSlot,request.Mode==2?(byte)2:(byte)0));
                if(request.Mode==2||result.Result==LocalCargoTransportStatus.Replay)
                {
                    var assets=result.Assets!;
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)),token);
                    if(request.Mode==2&&assets.PersonalCargoCapacity>0)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.CargoPacket(assets,2)),token);
                    if(assets.AccountCargoCapacity>0)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.CargoPacket(assets,12)),token);
                    if(request.Mode==2)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.CommonInventoryPacket(assets)),token);
                }
                else if(result.Assets is {AccountCargoCapacity:>0} assets)
                {
                    // reason0 clears a byte of the local equipment before moving it.
                    // Restore the committed core after the callback has used list0.
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.CargoPacket(assets,12)),token);
                }
            }
            else await Reply(LocalCargoTransportPackets.Rejected(result.Error));
            await context.RecordResultAsync("LocalCargoTransport"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.StoneSlot,request.EquipmentSlot,request.Mode,request.CharacterSlot,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalCargoTransport"+result.Result,result.Reason);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                LocalCargoTransportPackets.Opcode,packet.Sequence,body),token);
        }
    }
}
