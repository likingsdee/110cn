using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalAvatarDisassemblyModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,uint,IEnumerable<uint>> prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,202),new Handler(prepare));}
    private sealed class Handler(Action<byte,uint,IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAvatarDisassemblyPackets.Read(packet.Body);
            try
            {
                var c=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("No disassembly character");
                var target=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==dto.Slot&&x.Template.TemplateId==dto.Template)
                    ??throw new InvalidDataException("Disassembly target changed");
                var emblems=new List<uint>();
                if(target.Avatar is {} detail)for(int at=0;at<detail.Sockets.Length;at+=6)
                {
                    uint id=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(detail.Sockets.AsSpan(at+2,4));if(id is not (0 or uint.MaxValue))emblems.Add(id);
                }
                await Task.Run(()=>prepare(c.Job,dto.Template,emblems),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,202,packet.Sequence,LocalAvatarDisassemblyPackets.Rejected()),token);
                await context.RecordResultAsync("LocalAvatarDisassemblyRejected",ex.Message);return new("LocalAvatarDisassemblyRejected",ex.Message);
            }
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect=await context.Session.SubmitAsync(new LocalAvatarDisassemblyCommand(packet.Sequence,dto.Slot,dto.Template),token);
            var result=effect.Outcome as LocalAvatarDisassemblyOutcome??throw new ProtocolException("Disassembly owner omitted result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Disassembly owner retired");
            byte[] ack=LocalAvatarDisassemblyPackets.Rejected();
            if(result.Result==LocalAvatarCompoundStatus.Used)
            {
                var old=before??throw new ProtocolException("Disassembly omitted its input inventory");
                var rewards=LocalAssetMutations.Granted(old,result.Assets!).Select(g=>
                {
                    var row=LocalItemRules.All(result.Assets!).Single(x=>x.Location==0&&x.Slot==g.Slot&&x.Template.TemplateId==g.TemplateId);
                    return(g.Slot,g.TemplateId,row.Count);
                }).ToArray();
                ack=LocalAvatarDisassemblyPackets.Accepted(dto.Slot,rewards);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,202,packet.Sequence,ack),token);
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(result.Assets!)),token);
                var c=result.Account.Selected!;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)),token);
            }
            await context.RecordResultAsync("LocalAvatarDisassembly"+result.Result,result.Reason??"Committed disassembly; ClientUI NOT_OBSERVED");return new("LocalAvatarDisassembly"+result.Result,result.Reason);
        }
    }
}
