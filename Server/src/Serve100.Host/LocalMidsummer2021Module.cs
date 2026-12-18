using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalMidsummer2021Module
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Projection(route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1910),LocalSessionProjectionGate.Serialize(new Handler()));
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalMidsummer2021Request request;
            try{request=LocalMidsummer2021Packets.Read(packet.Body);}
            catch(ProtocolException)
            {
                await Send(context,packet.Sequence,1,1910,LocalMidsummer2021Packets.Rejected(),token);
                return new("LocalMidsummer2021Rejected","Unsupported native request shape");
            }
            var effect=await context.Session.SubmitAsync(new LocalMidsummer2021Command(packet.Sequence,request.Action),token);
            var outcome=effect.Outcome as LocalMidsummer2021Outcome??throw new ProtocolException("Midsummer commerce omitted its outcome");
            if(outcome.Result==LocalMidsummer2021Status.LeaseLost)throw new ProtocolException("Midsummer account owner was retired");
            bool success=outcome.Result is LocalMidsummer2021Status.Drawn or LocalMidsummer2021Status.Claimed or LocalMidsummer2021Status.Replay;
            var frames=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(success&&outcome.Assets is {} assets)
            {
                frames.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                frames.Add((0,13,LocalAssetsModule.CommonInventoryPacket(assets)));
            }
            frames.Add((1,1910,success?LocalMidsummer2021Packets.Accepted():LocalMidsummer2021Packets.Rejected()));
            if(outcome.Assets is {} current)
            {
                var state=current.Summer2021;
                frames.Add((0,2090,LocalMidsummer2021Packets.Snapshot(success?outcome.ResultIndex:-1,state.Chance,state.ClaimedMask,state.CompleteClaimed)));
            }
            var encoded=frames.Select(frame=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,frame.Class,frame.Opcode,packet.Sequence,frame.Body)).ToArray();
            foreach(var frame in encoded)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalMidsummer2021"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Action,outcome.ResultIndex,outcome.Reason,State=outcome.Assets?.Summer2021,ClientUI="NOT_OBSERVED"}));
            return new("LocalMidsummer2021"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class Projection(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(before is {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                &&account is {Selected:{} selected}
                &&LocalAssetsModule.IsInitialInventoryProjection(result,account,context.Session.Snapshot.Get<LocalChannelState>())
                &&before.OwnerGuid==account.OwnerGuid
                &&before.Epoch==account.Epoch&&prior.Id==selected.Id&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                &&LocalEntryRules.Owns(account,context.Session.Id)&&assets.Owner==account.OwnerGuid&&assets.Epoch==account.Epoch
                &&assets.CharacterId==selected.Id&&assets.Revision==selected.Revision&&assets.Summer2021==account.Summer2021)
            {
                // Explicit server design: proactively send complete committed
                // state after the existing asset/town projection, not a fake query.
                var state=assets.Summer2021;
                await Send(context,packet.Sequence,0,2090,LocalMidsummer2021Packets.Snapshot(-1,state.Chance,state.ClaimedMask,state.CompleteClaimed),token);
            }
            return result;
        }
    }
    private static ValueTask Send(RouteContext context,ushort sequence,byte cls,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,sequence,body),token);
}
