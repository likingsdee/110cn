using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarDyeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:490})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,490),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAvatarDyePackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalAvatarDyeCommand(packet.Sequence,request.Source,request.Avatar),token);
            var outcome=result.Outcome as LocalAvatarDyeOutcome??throw new ProtocolException("Dye owner omitted its result");
            if(outcome.Result==LocalAvatarDyeStatus.LeaseLost)throw new ProtocolException("Dye account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalAvatarDyeStatus.Used or LocalAvatarDyeStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Dye omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var rows=character.Gameplay.SpecialAssets.Items;
                var target=rows.Single(x=>x.Location==1&&x.Slot==request.Avatar);
                bodies.Add((1,490,outcome.Result==LocalAvatarDyeStatus.Used
                    ?LocalAvatarDyePackets.Accepted(request.Avatar,target.Avatar!.Colors.AsSpan()):LocalAvatarDyePackets.Rejected()));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(rows.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            else bodies.Add((1,490,LocalAvatarDyePackets.Rejected()));
            // Native ACK modifies the old target object. Replace the bags only
            // afterwards, and never repeat that success callback on replay.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAvatarDye"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.Avatar,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarDye"+outcome.Result,outcome.Reason);
        }
    }
}
