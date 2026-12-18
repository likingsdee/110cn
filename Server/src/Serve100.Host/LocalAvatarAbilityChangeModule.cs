using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarAbilityChangeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<IEnumerable<uint>>? prepare=null)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:451})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,451),new Handler(prepare));
    }
    private sealed class Handler(Action<IEnumerable<uint>>? prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAvatarAbilityChangePackets.Read(packet.Body);
            // Prepare only the two owned instances, outside the session writer.
            // Request-supplied template IDs cannot populate the resource cache.
            if(prepare is not null&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} ownedCharacter} account
                &&LocalEntryRules.Owns(account,context.Session.Id)
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} ownedAssets&&ownedAssets.Current(account)
                &&LocalItemRules.All(ownedAssets).Any(x=>x.Location==0&&x.Slot==request.Source&&x.Template.TemplateId==request.SourceTemplate)
                &&ownedCharacter.Gameplay.SpecialAssets.Items.Any(x=>x.Location==1&&x.Slot==request.Avatar&&x.Template.TemplateId==request.AvatarTemplate))
                prepare([request.SourceTemplate,request.AvatarTemplate]);
            var result=await context.Session.SubmitAsync(new LocalAvatarAbilityChangeCommand(packet.Sequence,request.Source,
                request.SourceTemplate,request.Avatar,request.AvatarTemplate,request.Ability),token);
            var outcome=result.Outcome as LocalAvatarAbilityChangeOutcome??throw new ProtocolException("Avatar ability owner omitted its result");
            if(outcome.Result==LocalAvatarAbilityChangeStatus.LeaseLost)throw new ProtocolException("Avatar ability account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalAvatarAbilityChangeStatus.Used or LocalAvatarAbilityChangeStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Avatar ability omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // ACK451's result dialog retains the existing avatar object.
                // Replace that container before the callback obtains its pointer.
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)));
                bodies.Add((1,451,outcome.Result==LocalAvatarAbilityChangeStatus.Used
                    ?LocalAvatarAbilityChangePackets.Accepted(request.Avatar,request.Ability):LocalAvatarAbilityChangePackets.Rejected()));
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            else bodies.Add((1,451,LocalAvatarAbilityChangePackets.Rejected()));
            // Correct the source box count after the callback; never replace the
            // avatar container after its result dialog has retained the target.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAvatarAbilityChange"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.SourceTemplate,request.Avatar,request.AvatarTemplate,request.Ability,outcome.Reason,
                    Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarAbilityChange"+outcome.Result,outcome.Reason);
        }
    }
}
