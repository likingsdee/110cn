using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetRenameModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:100})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,100),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalPetRenamePackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalPetRenameCommand(packet.Sequence,request.Slot,request.Kind,request.Name),token);
            var result=effect.Outcome as LocalPetRenameOutcome??throw new ProtocolException("Pet rename owner omitted its outcome");
            if(result.Result==LocalPetRenameStatus.LeaseLost)throw new ProtocolException("Pet rename owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,100,result.Result==LocalPetRenameStatus.Used?LocalPetRenamePackets.Accepted(request.Slot):LocalPetRenamePackets.Rejected())};
            if(result.Result is LocalPetRenameStatus.Used or LocalPetRenameStatus.Replay)
            {
                var character=result.Account.Selected??throw new ProtocolException("Rename omitted its committed character");
                var assets=result.Assets??throw new ProtocolException("Rename omitted its committed card inventory");
                var rows=character.Gameplay.SpecialAssets.Items;var pet=rows.Single(x=>x.Location==3&&x.Slot==26);
                bodies.Add((0,101,LocalPetRenamePackets.Renamed(character.Id,pet.Pet!.Name)));
                bodies.Add((0,105,LocalSpecialAssetsPackets.Creatures(rows.Where(x=>x.Pet is not null).Select(x=>LocalSpecialAssetsModule.CreatureView(x,names:context.PetNames)).ToArray())));
                bodies.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(character,assets)));
            }
            // ACK first: its native callback must see the old source quantity.
            // Replays only refresh absolute state and never repeat that callback.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalPetRename"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Slot,request.Kind,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalPetRename"+result.Result,result.Reason);
        }
    }
}
