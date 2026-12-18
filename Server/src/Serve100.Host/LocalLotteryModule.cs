using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalLotteryModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,27),new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalLotteryPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalLotteryOpenCommand(packet.Sequence,request.SourceSlot,request.DoubleReward),token);
            if(result.Outcome is LocalCommerceOutcome rune)
                return await LocalRuneGiftModule.ProjectAsync(packet,context,request,rune,token);
            var outcome=result.Outcome as LocalLotteryOutcome??throw new ProtocolException("Lottery owner omitted its outcome");
            if(outcome.Result==LocalLotteryStatus.LeaseLost)throw new ProtocolException("Lottery account owner is retired");
            byte[] reply;
            if(outcome.Result==LocalLotteryStatus.Opened)
            {
                var reward=outcome.Reward??throw new ProtocolException("Lottery commit omitted its actual reward");
                if(!LocalLotteryRules.SupportsReward(reward.Template)||reward.Location!=0)
                    throw new ProtocolException("Lottery reply requires an ordinary bag reward");
                reply=LocalLotteryPackets.Opened(request.SourceSlot,LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(reward)),material:reward.Template.Kind==LocalItemKind.Stackable);
            }
            else reply=LocalLotteryPackets.Rejected();
            // The original ACK reads/decrements the old source slot before
            // inserting the reward. Prepare all frames, then ACK before N13.
            // Replay returns failure plus authoritative inventory; a second
            // success would decrement the source a second time in the client.
            var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,27,packet.Sequence,reply)};
            if(outcome.Assets is {} assets)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalLottery"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.SourceSlot,request.DoubleReward,outcome.Reason,ClientUI="NOT_OBSERVED"}));
            return new("LocalLottery"+outcome.Result,outcome.Reason);
        }
    }
}
