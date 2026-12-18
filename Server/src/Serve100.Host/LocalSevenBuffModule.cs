using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;
public static class LocalSevenBuffModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,897),new Handler());}
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!LocalSevenBuffPackets.ReadKnownReport(packet.Body))
            {
                // These two real HP/MP reports have a separate effect owner.
                // Refuse without retiring the connection or spending slot3.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,897,packet.Sequence,
                    LocalSevenBuffPackets.Unsupported()),token);
                await context.RecordResultAsync("LocalCharacterServiceUnsupported","Known HP/MP report has no implemented entitlement/effect owner; no changes");
                return new("LocalCharacterServiceUnsupported");
            }
            var result=await context.Session.SubmitAsync(new LocalSevenBuffCommand(),token);
            var outcome=result.Outcome as LocalSevenBuffOutcome??throw new ProtocolException("Seven-buff owner omitted its outcome");
            if(outcome.Result==LocalSevenBuffStatus.LeaseLost)throw new ProtocolException("Seven-buff account owner retired");
            if(outcome.Account.Selected is {} character)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,897,packet.Sequence,
                    LocalCharacterServiceModule.Packet(outcome.Account.Premium.Services,character.Gameplay.CharacterServices,DateTimeOffset.UtcNow,
                        LocalHpMpRecoveryReceipt.Used(outcome.Account,context.Session.Snapshot.Get<LocalDungeonState>(),context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()))),token);
            await context.RecordResultAsync("LocalSevenBuff"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalSevenBuff"+outcome.Result,outcome.Reason);
        }
    }
}
