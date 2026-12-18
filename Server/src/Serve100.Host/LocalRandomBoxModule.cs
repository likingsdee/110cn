using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRandomBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1122),new Handler());}

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalRandomBoxPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalRandomBoxOpenCommand(packet.Sequence,request.SourceSlot,request.SourceTemplateId,
                request.KeySlot,request.KeyTemplateId,request.Count),token);
            var outcome=result.Outcome as LocalRandomBoxOutcome??throw new ProtocolException("Random-box owner omitted its outcome");
            if(outcome.Result==LocalRandomBoxStatus.LeaseLost)throw new ProtocolException("Random-box account owner is retired");
            byte[] reply=outcome.Result==LocalRandomBoxStatus.Opened
                ?LocalRandomBoxPackets.Opened(request.SourceSlot,request.KeySlot,request.Count,outcome.Rewards.Select(row=>
                    LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(row) with {CountOrQuality=row.Count})).ToArray())
                :LocalRandomBoxPackets.Rejected();
            var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1122,packet.Sequence,reply)};
            if(outcome.Result!=LocalRandomBoxStatus.Opened)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,LocalServerNoticePackets.Announcement(outcome.Reason??"圣者遗物箱开启失败（请检查背包空位或钥匙数量）")));
            if(outcome.Assets is {} assets)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalRandomBox"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.SourceSlot,request.SourceTemplateId,request.KeySlot,request.KeyTemplateId,request.Count,outcome.Reason,ClientUI="NOT_OBSERVED"}));
            return new("LocalRandomBox"+outcome.Result,outcome.Reason);
        }
    }
}
