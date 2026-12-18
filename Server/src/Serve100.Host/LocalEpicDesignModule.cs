using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEpicDesignModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<uint,uint> prepare)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.EpicDesign,
                    LocalSessionProjectionGate.Serialize(new Handler(prepare)))):route;
    }
    private static string FailureNotice(string? reason)=>reason switch
    {
        "Epic design requires a ready town" or "Equipment crafting requires a living ready town character"=>"请返回城镇，待角色就绪后再使用设计图。",
        "Epic design source slot is empty"=>"该位置已没有设计图，请重新选择。",
        "Epic design source identity or qualification changed"=>"这张设计图当前无法使用，请检查使用条件和物品状态。",
        "Epic design selected equipment slot is empty"=>"所选位置已没有装备，请重新选择。",
        "Epic design does not list the selected equipment"=>"该设计图的制作清单中没有所选装备。",
        "Epic design requires matching permanent unsealed unlocked equipment and permanent same-part result"=>"所选装备或制作结果不满足转换条件，请核对装备状态和穿戴要求。",
        "Epic design source resource is unavailable" or "Epic design input resource is unavailable" or "Epic design output resource is unavailable"=>"制作所需的物品资料暂不可用。",
        "Epic design request has unsupported source or target arguments"=>"请重新选择设计图和要制作的装备。",
        _=>"暂时无法使用这张史诗装备设计图。"
    };
    private sealed class Handler(Action<uint,uint> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalItemActionModule.Request(context);
            var request=new LocalEpicDesignCommand(packet.Sequence,dto.Slot,dto.Argument0,dto.Argument1,dto.List,dto.Reserved,dto.Action);
            bool replay=context.Session.Snapshot.Get<LocalEpicDesignReplay>()?.Request==request;
            if(!replay)try
            {
                var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Epic design has no current inventory");
                var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==dto.Slot)
                    ??throw new InvalidDataException("Epic design source slot is empty");
                var target=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==dto.Argument0&&x.Slot==dto.Argument1)
                    ??throw new InvalidDataException("Epic design selected equipment slot is empty");
                await Task.Run(()=>prepare(source.Template.TemplateId,target.Template.TemplateId),token);
            }
            catch(InvalidDataException ex)
            {
                await Send(1,507,LocalQuestTicketPackets.Rejected(dto));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(FailureNotice(ex.Message)));
                await context.RecordResultAsync("LocalEpicDesignRejected",ex.Message);return new("LocalEpicDesignRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var outcome=effect.Outcome as LocalEpicDesignOutcome??throw new ProtocolException("Epic design owner omitted its result");
            if(outcome.Result==LocalEpicDesignStatus.LeaseLost)throw new ProtocolException("Epic design account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,outcome.Result==LocalEpicDesignStatus.Used?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto))};
            if(outcome.Result is LocalEpicDesignStatus.Used or LocalEpicDesignStatus.Replay)
            {
                var assets=outcome.Assets??throw new ProtocolException("Epic design omitted committed inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                if(request.TargetList==3)
                {
                    bodies.Add((0,14,LocalAssetsModule.WornPacket(assets)));
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true)));
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))bodies.Add((0,row.Opcode,row.Body));
                }
            }
            else bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                outcome.Result==LocalEpicDesignStatus.PersistenceFailure?"史诗装备制作保存失败，请稍后重试。":FailureNotice(outcome.Reason))));
            // The ACK reader is native-confirmed. The authoritative refresh order
            // below is this server's policy; an original-server trace was not observed.
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalEpicDesign"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.Slot,dto.Argument0,dto.Argument1,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalEpicDesign"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        }
    }
}
