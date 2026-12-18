using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalGuildApplicationHandler:IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var r=LocalGuildPackets.ReadApplication(packet.Opcode,packet.Body);
        if(context.NativeRequestIsNew==false&&packet.Opcode is 348 or 349 or 351)
            return new("GuildApplicationStale");
        var command=new LocalGuildApplicationCommand(packet.Opcode,r.Name,r.Message,r.Reference,r.Server);
        var result=await Query(command,context,token);
        var guild=result.View?.Guild;
        switch(packet.Opcode)
        {
            case 348:
                if(!result.Accepted){await Send(1,348,LocalGuildPackets.Rejected());break;}
                var ack=LocalGuildPackets.Applied(guild!.Id,guild.Name,guild.Master,guild.MemberCount,guild.RecruitmentMode);
                if(result.View!.JoinedGuild is {} joined)
                    await DeliverJoinAsync(packet,context,result,joined,ack,token);
                else await Send(1,348,ack);
                break;
            case 349:
                // The native cancel sender follows with C365 to reload its pending slot.
                if(!result.Accepted)await Send(0,488,LocalServerNoticePackets.Announcement("公会申请撤回失败，请刷新申请状态。"));
                break;
            case 351:await RefreshListAsync(context,packet.Sequence,token);break;
            case 352:await Send(1,352,List(result));break;
            case 365:
                if(result.Accepted)await Send(0,308,LocalGuildPackets.PendingApplication(guild?.Id??0,guild?.Name??"",guild?.Master??"",guild?.MemberCount??0,guild?.Promotion??""));
                break;
            case 736:
                await Send(1,736,result.Accepted?LocalGuildPackets.AccountApplications(result.View!.AccountRows.Select(a=>(a.Character,a.Guild)).ToArray()):LocalGuildPackets.Rejected());
                break;
        }
        return new(result.Status,result.Reason);
        ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
    }

    private static async ValueTask DeliverJoinAsync(WirePacket packet,RouteContext context,LocalGuildApplicationOutcome outcome,
        LocalGuildSnapshot guild,byte[] ack,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var character=account.Selected!;
        byte grade=character.Gameplay.Guild!.Grade;
        var view=LocalGuildModule.InfoView(guild);
        byte[] Frame(byte cls,ushort opcode,byte[] body)
            =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body);
        var frames=new List<byte[]>{Frame(1,348,ack)};
        bool joined=!outcome.StateChanges.IsEmpty;
        byte[]? announcement=null;
        if(joined)
        {
            announcement=Frame(0,58,LocalGuildPackets.MemberJoined(view,character.Id,character.Name));
            frames.Add(announcement);
            frames.Add(Frame(0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(character))));
        }
        frames.Add(Frame(0,70,LocalGuildPackets.Info(view,grade,context.Client110Bridge)));
        frames.Add(Frame(0,127,[grade]));
        frames.Add(Frame(0,308,[0]));
        if(guild.Hall is {} hall)frames.Add(LocalGuildModule.HallFrame(hall,packet.Sequence));
        await LocalSocialDelivery.SendFramesAsync(context,frames,token);
        if(announcement is null)return;

        foreach(var peer in (context.OnlinePeers?.Invoke()??[]).DistinctBy(p=>p.Session))
        {
            var observer=peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(ReferenceEquals(peer.Session,context.Session)||observer?.Selected is not {} member
                ||member.Gameplay.Guild?.Id!=guild.Id||!guild.Members.Any(m=>m.Id==member.Id)
                ||!LocalEntryRules.Owns(observer,peer.Session.Id))continue;
            bool Current()
            {
                var state=peer.Session.Snapshot;
                var current=state.Get<LocalAccountSnapshot>();
                var joining=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                return state.Active&&current?.OwnerGuid==observer.OwnerGuid&&current.Epoch==observer.Epoch
                    &&current.Selected?.Id==member.Id&&current.Selected.Gameplay.Guild?.Id==guild.Id
                    &&joining?.OwnerGuid==account.OwnerGuid&&joining.Epoch==account.Epoch
                    &&joining.Selected?.Id==character.Id&&joining.Selected.Gameplay.Guild?.Id==guild.Id;
            }
            if(peer.TrySendProjection is {} enqueue)enqueue([announcement],Current,static()=>{});
            else await LocalSocialDelivery.SendFramesAsync(peer with
            {
                SendAsync=(bytes,cancellation)=>Current()?peer.SendAsync(bytes,cancellation):ValueTask.CompletedTask
            },[announcement],CancellationToken.None);
        }
    }

    internal static async ValueTask RefreshListAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var result=await Query(new(352),context,token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,352,sequence,List(result)),token);
    }
    private static byte[] List(LocalGuildApplicationOutcome result)
        =>result.Accepted?LocalGuildPackets.ApplicationList(result.View!.Rows.Select(r=>new LocalGuildApplicantRow(
            r.Character,r.Name,r.Job,r.Grow,r.Level,r.Message,r.Created)).ToArray()):LocalGuildPackets.Rejected(36);
    private static async ValueTask<LocalGuildApplicationOutcome> Query(LocalGuildApplicationCommand command,RouteContext context,CancellationToken token)
        =>(await context.Session.SubmitAsync(command,token)).Outcome as LocalGuildApplicationOutcome??throw new ProtocolException("Guild application outcome is missing");
}
