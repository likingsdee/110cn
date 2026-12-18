using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalHpMpModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:897}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!LocalHpMpRecoveryPackets.IsOrdinaryReport(packet.Body))return await inner.HandleAsync(packet,context,token);
            var result=await context.Session.SubmitAsync(new LocalHpMpRecoveryCommand(),token);
            var outcome=result.Outcome as LocalHpMpRecoveryOutcome??throw new ProtocolException("HP/MP recovery owner omitted its outcome");
            if(outcome.Result==LocalHpMpRecoveryStatus.LeaseLost)throw new ProtocolException("HP/MP recovery owner retired");
            if(outcome.Result is LocalHpMpRecoveryStatus.Recovered or LocalHpMpRecoveryStatus.Replay)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,897,packet.Sequence,
                    LocalCharacterServiceModule.Packet(outcome.Account.Premium.Services,outcome.Account.Selected!.Gameplay.CharacterServices,DateTimeOffset.UtcNow,
                        LocalHpMpRecoveryReceipt.Used(outcome.Account,context.Session.Snapshot.Get<LocalDungeonState>(),context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()))),token);
            else
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,897,packet.Sequence,LocalSevenBuffPackets.Unsupported()),token);
            await context.RecordResultAsync("LocalHpMpRecovery"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalHpMpRecovery"+outcome.Result,outcome.Reason);
        }
    }
}
