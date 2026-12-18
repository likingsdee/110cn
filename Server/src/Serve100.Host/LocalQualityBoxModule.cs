using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalQualityBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalQualityBoxPackets.Opcode),new Handler(LocalQualityBoxPackets.Opcode));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalQualityBoxPackets.MythologyOpcode),new Handler(LocalQualityBoxPackets.MythologyOpcode));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalQualityBoxPackets.MythologySingleOpcode),new Handler(LocalQualityBoxPackets.MythologySingleOpcode));
    }
    private sealed class Handler(ushort opcode):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort targetSlot,sourceSlot,mode=0,selection=0;uint targetTemplate=0;
            if(opcode==LocalQualityBoxPackets.MythologySingleOpcode)
            {
                var request=LocalQualityBoxPackets.ReadMythologySingle(packet.Body);
                // The live client numbers the exclusive attributes from zero. An out-of-range
                // ordinal is left to the rule layer so the UI receives a normal rejection ACK
                // instead of a protocol error, which the host treats as a fatal violation.
                targetSlot=request.TargetSlot;sourceSlot=request.SourceSlot;selection=request.Option;
            }
            else if(opcode==LocalQualityBoxPackets.MythologyOpcode)
            {
                var request=LocalQualityBoxPackets.ReadMythology(packet.Body);
                targetSlot=request.TargetSlot;sourceSlot=request.SourceSlot;
            }
            else
            {
                var request=LocalQualityBoxPackets.Read(packet.Body);
                // The trailing U16 is the request mode; on the mythology source's opcode81 request
                // the same value is the attribute ordinal the rule layer consumes.
                targetSlot=request.TargetSlot;targetTemplate=request.TargetTemplate;sourceSlot=request.SourceSlot;
                mode=request.Mode;selection=request.Mode;
            }
            // The single-attribute box shares the mythology reset family's bare result byte.
            bool reset=opcode!=LocalQualityBoxPackets.Opcode;
            var effect=await context.Session.SubmitAsync(new LocalQualityBoxCommand(packet.Sequence,targetSlot,targetTemplate,sourceSlot,mode,opcode,selection),token);
            var result=effect.Outcome as LocalQualityBoxOutcome??throw new ProtocolException("Quality box owner omitted outcome");
            if(result.Result==LocalQualityBoxStatus.LeaseLost)throw new ProtocolException("Quality box owner is retired");
            bool success=result.Result is LocalQualityBoxStatus.Used or LocalQualityBoxStatus.Replay;
            var frames=new List<byte[]>();
            if(success)
            {
                var applied=result.Applied??throw new ProtocolException("Quality box omitted committed debit");
                var assets=result.Assets??throw new ProtocolException("Quality box omitted committed assets");
                var rows=LocalItemRules.All(assets);
                var target=rows.Single(x=>x.Location==0&&x.Slot==targetSlot);
                var source=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==sourceSlot);
                // Native order keeps the target object alive before the ACK closes the UI;
                // the mythology reset family refreshes the debit before its bare result byte.
                frames.Add(Update(packet.Sequence,target));
                if(reset)frames.Add(Source(packet.Sequence,sourceSlot,source));
                frames.Add(Ack(packet.Sequence,opcode,reset?LocalQualityBoxPackets.MythologyAccepted():LocalQualityBoxPackets.Accepted(applied.SourceSlot,applied.Remaining)));
                if(!reset)frames.Add(Source(packet.Sequence,sourceSlot,source));
            }
            else
            {
                frames.Add(Ack(packet.Sequence,opcode,LocalQualityBoxPackets.Rejected()));
            }
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalQualityBox"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {opcode,targetSlot,targetTemplate,sourceSlot,selection,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalQualityBox"+result.Result,result.Reason);
        }
        private static byte[] Update(ushort sequence,LocalItemAsset target)
            =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,sequence,LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(target)],[]));
        private static byte[] Source(ushort sequence,ushort slot,LocalItemAsset? source)
            =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,sequence,source is null
                ?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
                :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(source)],[]));
        private static byte[] Ack(ushort sequence,ushort opcode,byte[] body)
            =>PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body);
    }
}
