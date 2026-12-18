using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWatcherGaugeBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.WatcherGaugeBox,new Handler())):route;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalItemActionModule.Request(context);
            // C507 has no C44 native-reference token or template field. The
            // constant below is the expected resource, checked against the real
            // current slot by the same potion owner and prepared transaction.
            var command=new LocalPotionUseCommand(packet.Sequence,use.Slot,use.List,0,LocalPotionRules.WatcherGaugeBox,use.Reserved)
                {Action507=new(use.Action,use.Argument0,use.Argument1)};
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalPotionOutcome??throw new ProtocolException("Watcher gauge owner omitted its result");
            if(outcome.Result==LocalPotionStatus.LeaseLost)throw new ProtocolException("Watcher gauge account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,outcome.Result==LocalPotionStatus.Used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use))};
            if(outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Watcher gauge result omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,use.Slot)));
                // N2086 is an absolute setter. Replay can repair a post-COMMIT
                // send failure while the failure ACK avoids a second local debit.
                bodies.Add((0,2086,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(character.Gameplay))));
            }
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalWatcherGaugeBox"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.Slot,use.Action,outcome.Reason,Gauge=outcome.Account.Selected?.Gameplay.WatcherGauge,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalWatcherGaugeBox"+outcome.Result,outcome.Reason);
        }
    }
}
