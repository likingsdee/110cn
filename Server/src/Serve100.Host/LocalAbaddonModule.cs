using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAbaddonModule
{
    // Install before LocalRevivalModule, which supplies the shared projection gate.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:1701 or 1702 or 1703})yield return route;
        foreach(ushort opcode in new ushort[]{1701,1702,1703})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==1703)
            {
                var hp=LocalAbaddonMechanicsPackets.ReadHp(packet.Body);
                command=new LocalAbaddonHpCommand(hp.Kind,hp.Actor,hp.Monster,hp.Hp,packet.Body.ToImmutableArray());
            }
            else
            {
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                command=packet.Opcode==1701?new LocalAbaddonTimerCommand():new LocalAbaddonTimeoutCommand();
            }
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalAbaddonMechanicsOutcome??throw new ProtocolException("Abaddon clock has no current owner");
            // Native writers are fire-and-forget; no guessed ACK or timer packet.
            await context.RecordResultAsync("LocalAbaddon"+outcome.Status,$"run={outcome.Run.RunId}; opcode={packet.Opcode}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalAbaddon"+outcome.Status,outcome.Reason);
        }
    }
    public static async ValueTask ProjectMailAsync(LocalAccountSnapshot account,long id,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(id==0)return;
        var mail=account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId==id);
        if(mail.Attachments.IsEmpty||mail.Attachments.Any(a=>a.Claimed||a.Asset.InstanceId==Guid.Empty))
            throw new ProtocolException("Abaddon mail projection lacks its actual committed attachment");
        foreach(var attachment in mail.Attachments)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1723,sequence,
                LocalAbaddonMechanicsPackets.Mailed(attachment.Asset.Template.TemplateId,attachment.Asset.Count)),token);
        await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,account,token);
    }
}
