using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalEmblemCompoundModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>> prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,256),new Handler(prepare));}
    private sealed class Handler(Action<IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var rows=LocalEmblemCompoundPackets.Read(packet.Body);
            try
            {
                var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("No compound inventory");
                var inventory=LocalItemRules.All(assets).ToArray();
                foreach(var row in rows)if(!inventory.Any(i=>i.Location==0&&i.Slot==row.Slot&&i.Template.TemplateId==row.Template))throw new InvalidDataException("Emblem source changed");
                await Task.Run(()=>prepare(rows.Select(r=>r.Template)),token);
            }
            catch(Exception ex)when(ex is InvalidDataException or IOException)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,256,packet.Sequence,LocalEmblemCompoundPackets.Rejected()),token);
                await context.RecordResultAsync("LocalEmblemCompoundRejected",ex.Message);return new("LocalEmblemCompoundRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(new LocalEmblemCompoundCommand(packet.Sequence,rows.Select(r=>new LocalEmblemCompoundInput(r.Slot,r.Template)).ToImmutableArray()),token);
            var result=effect.Outcome as LocalEmblemCompoundOutcome??throw new ProtocolException("Compound owner omitted its result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Compound owner retired");
            var ack=result.Result==LocalAvatarCompoundStatus.Used?LocalEmblemCompoundPackets.Accepted(result.Rewards.Select(g=>(g.Template,g.Count))):LocalEmblemCompoundPackets.Rejected();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,256,packet.Sequence,ack),token);
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(result.Assets!)),token);
            await context.RecordResultAsync("LocalEmblemCompound"+result.Result,result.Reason??"Committed; ClientUI NOT_OBSERVED");
            return new("LocalEmblemCompound"+result.Result,result.Reason);
        }
    }
}
