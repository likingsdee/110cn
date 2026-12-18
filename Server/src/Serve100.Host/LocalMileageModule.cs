using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMileageModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.Mileage,new Handler())):route;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalItemActionModule.Request(context);
            var effect=await context.Session.SubmitAsync(new LocalMileageItemCommand(packet.Sequence,dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1),token);
            var result=effect.Outcome as LocalMileageItemOutcome??throw new ProtocolException("Mileage item returned an unexpected owner result");
            if(result.Result==LocalMileageItemStatus.LeaseLost)throw new ProtocolException("Mileage item account owner was retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,result.Result==LocalMileageItemStatus.Used?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto))};
            if(result.Result is LocalMileageItemStatus.Used or LocalMileageItemStatus.Replay)
            {
                var assets=result.Assets??throw new ProtocolException("Mileage item omitted its committed assets");
                bodies.Add((0,413,LocalMileagePackets.Snapshot(assets.Mileage.Balance,assets.Mileage.ByCashshop,assets.Mileage.Today)));
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,dto.Slot)));
            }
            var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,body.Class,body.Opcode,packet.Sequence,body.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalMileageItem"+result.Result,$"slot={dto.Slot}; reason={result.Reason}; UI=NOT_OBSERVED");
            return new("LocalMileageItem"+result.Result,result.Reason);
        }
    }
}
