using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarCompoundModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,IEnumerable<uint>> prepare,Action<byte>? prepareMemory=null)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,99),new Handler(prepare,prepareMemory));}
    private sealed class Handler(Action<byte,IEnumerable<uint>> prepare,Action<byte>? prepareMemory):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAvatarCompoundPackets.Read(packet.Body);
            var request=new LocalAvatarCompoundCommand(packet.Sequence,dto.Source,dto.First,dto.FirstTemplate,dto.Second,dto.SecondTemplate,dto.Product,dto.Ability,dto.RandomStyle,dto.Kind);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            try
            {
                if(account?.Selected is {} c)await Task.Run(()=>prepare(c.Job,[request.FirstTemplate,request.SecondTemplate]),token);
                if(account?.Selected is {} memoryCharacter&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                    &&LocalItemRules.All(assets).Any(x=>x.Location==0&&x.Slot==request.Source&&x.Template.TemplateId==2683630)
                    &&prepareMemory is not null)await Task.Run(()=>prepareMemory(memoryCharacter.Job),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,99,packet.Sequence,LocalAvatarCompoundPackets.Rejected()),token);
                await context.RecordResultAsync("LocalAvatarCompoundRejected",ex.Message);return new("LocalAvatarCompoundRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalAvatarCompoundOutcome??throw new ProtocolException("Compound owner omitted its result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Compound account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(result.Result==LocalAvatarCompoundStatus.Used)
                bodies.Add((1,99,LocalAvatarCompoundPackets.Accepted(dto,result.Products.Select(x=>new LocalAvatarCompoundProduct(x.Slot,x.Template.TemplateId,LocalSpecialAssetsModule.AvatarRemainingSeconds(x,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),x.Attributes.Durability,
                    x.Avatar!.Sockets.ToArray(),x.Avatar.Colors.ToArray())).ToArray())));
            else bodies.Add((1,99,LocalAvatarCompoundPackets.Rejected()));
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c=result.Account.Selected??throw new ProtocolException("Compound has no committed character");
                var assets=result.Assets??throw new ProtocolException("Compound has no committed source bag");
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAvatarCompound"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.First,request.Second,request.Product,request.Kind,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarCompound"+result.Result,result.Reason);
        }
    }
}
