using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCharacterRenameModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:135 or 501})yield return route;
        foreach(ushort opcode in new ushort[]{135,501})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode));
    }
    private sealed class Handler(ushort opcode):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(opcode==501)command=new LocalCharacterRenameActivateCommand(packet.Sequence,LocalCharacterRenamePackets.ReadActivate(packet.Body));
            else {var request=LocalCharacterRenamePackets.ReadRename(packet.Body);command=new LocalCharacterRenameCommand(packet.Sequence,request.Index,request.OldName,request.NewName,request.Reason);}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalCharacterRenameOutcome??throw new ProtocolException("Character rename owner omitted its outcome");
            if(outcome.Result==LocalCharacterRenameStatus.LeaseLost)throw new ProtocolException("Character rename owner has retired");
            var body=outcome.Result is LocalCharacterRenameStatus.Activated or LocalCharacterRenameStatus.Changed?LocalCharacterRenamePackets.Accepted()
                :LocalCharacterRenamePackets.Rejected(outcome.Result==LocalCharacterRenameStatus.NameTaken?(ushort)20:opcode==135?(ushort)2:(ushort)19);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            await context.RecordResultAsync("LocalCharacterRename"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {opcode,outcome.Reason,Character=outcome.Account.Selected?.Id,ClientUI="NOT_OBSERVED"}));
            return new("LocalCharacterRename"+outcome.Result,outcome.Reason);
        }
    }
}
