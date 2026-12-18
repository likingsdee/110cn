using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarDrillModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,IEnumerable<uint>> prepare)
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,206),new Handler(prepare));
    }
    private sealed class Handler(Action<byte,IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAvatarDrillPackets.Read(packet.Body);
            try
            {
                var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("Drill has no selected character");
                if(!character.Gameplay.SpecialAssets.Items.Any(x=>x.Location==1&&x.Slot==request.Avatar&&x.Template.TemplateId==request.Template))
                    throw new InvalidDataException("Drill target no longer matches the selected avatar");
                await Task.Run(()=>prepare(character.Job,[request.Template]),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,206,packet.Sequence,LocalAvatarDrillPackets.Rejected()),token);
                await context.RecordResultAsync("LocalAvatarDrillRejected",ex.Message);return new("LocalAvatarDrillRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(new LocalAvatarDrillCommand(packet.Sequence,request.Source,request.Avatar,request.Template),token);
            var outcome=result.Outcome as LocalAvatarDrillOutcome??throw new ProtocolException("Drill owner omitted its result");
            if(outcome.Result==LocalAvatarDrillStatus.LeaseLost)throw new ProtocolException("Drill account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result is LocalAvatarDrillStatus.Used or LocalAvatarDrillStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Drill omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                var rows=character.Gameplay.SpecialAssets.Items;
                // The success dialog retains the avatar object. Publish the new avatar
                // bag first; replacing it after ACK leaves the dialog pointing at a retired object.
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(rows.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion)));
                bodies.Add((1,206,outcome.Result==LocalAvatarDrillStatus.Used
                    ?LocalAvatarDrillPackets.Accepted(request.Avatar,request.Source):LocalAvatarDrillPackets.Rejected()));
                // ACK decrements the ordinary source locally, so correct its bag afterwards.
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            }
            else bodies.Add((1,206,LocalAvatarDrillPackets.Rejected()));
            // Replay never repeats the success callback or its local source decrement.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAvatarDrill"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.Avatar,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarDrill"+outcome.Result,outcome.Reason);
        }
    }
}
