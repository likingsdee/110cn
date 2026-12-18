using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetHatchModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:102})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,102),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalPetHatchPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalPetHatchCommand(packet.Sequence,request.List,request.Slot),token);
            var result=effect.Outcome as LocalPetHatchOutcome??throw new ProtocolException("Pet hatch owner omitted its outcome");
            if(result.Result==LocalPetHatchStatus.LeaseLost)throw new ProtocolException("Pet hatch owner is retired");
            var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,102,packet.Sequence,
                result.Result==LocalPetHatchStatus.Hatched?LocalPetHatchPackets.Accepted():LocalPetHatchPackets.Rejected())};
            if(result.Result is LocalPetHatchStatus.Hatched or LocalPetHatchStatus.Replay)
            {
                var character=result.Account.Selected??throw new ProtocolException("Pet hatch omitted its committed character");
                var rows=character.Gameplay.SpecialAssets.Items;
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalSpecialAssetsModule.PetBagPacket(character,result.Assets??throw new ProtocolException("Pet hatch omitted its complete inventory"))));
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,105,packet.Sequence,
                    LocalSpecialAssetsPackets.Creatures(rows.Where(x=>x.Pet is not null).Select(x=>LocalSpecialAssetsModule.CreatureView(x,names:context.PetNames)).ToArray())));
            }
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalPetHatch"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.List,request.Slot,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalPetHatch"+result.Result,result.Reason);
        }
    }
}
