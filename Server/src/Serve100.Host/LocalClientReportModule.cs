using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalClientReportModule
{
    //194 is wrapped by LocalVideoCommunicationModule in GameplayRoutes so 362+5*N telemetry observes here while short legacy bodies stay on video call.
    internal static ImmutableArray<ushort> Opcodes { get; }=[1270,123,171,1256,1314,1563,1134,468,585,433,943,1566,744,1419,1280,1281,250,279,194,862,1499,1532,1927,465,417,682,122];
    internal static IFrameHandler CreateHandler()=>new Handler();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in Opcodes)
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Transport!=TransportKind.Game||packet.Direction!=PacketDirection.ClientToServer||packet.Class!=1)
                throw new ProtocolException("Client report requires Game C2S class 1");
            var report=LocalClientReportPackets.Read(packet.Opcode,packet.Body,client110:context.Client110Bridge);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account is not null)
            {
                var heartbeat=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
                if(heartbeat.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})
                    throw new ProtocolException("Client report from retired local account");
            }
            else if(packet.Opcode==1270)throw new ProtocolException("Connection check requires an admitted local account");
            token.ThrowIfCancellationRequested();
            // Reports also arrive before account admission/character selection. Observe only metadata;
            // never log device identifiers, raw opaque fields, or key history in business diagnostics.
            await context.RecordResultAsync("LocalClientReportMetadata",JsonSerializer.Serialize(new
            {
                report.Name,packet.Opcode,Length=packet.Body.Length,report.Count,report.Subtype,
                Phase=account?.Phase.ToString()??"BeforeAccount",report.Available
            }));
            if(context.Client110Bridge&&packet.Opcode==433)
            {
                // Native 110CN ACK 433 (0x142b76a40 -> 0x142b76cc0): U8(ok=1) + U8(count=0) refreshes 0x1d7 cleanly without error 0xbd4b.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,433,packet.Sequence,[1,0]),token);
                return new("Client110Report433Accepted",report.Name);
            }
            if(packet.Opcode is 433 or 943)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                    LocalClientReportPackets.Unavailable()),token);
                if(context.Client110Bridge&&packet.Opcode==943)
                    return new("LocalClientReportObserved",report.Name);
                return new("LocalClientFeatureUnavailable",report.Name+" business is not implemented");
            }
            // Native 110CN ACK 862 (0x143f62a40): result==1 completes cleanly with no trailing payload.
            if(context.Client110Bridge&&packet.Opcode==862)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,862,packet.Sequence,[1]),token);
                return new("Client110Report862Accepted",report.Name);
            }
            // C585 has an ACK callback that discards a U32; reports do not wait on it. No guessed ACK.
            if(context.Client110Bridge&&packet.Opcode==585&&!report.Available)
                return new("LocalClientReportObserved",report.Name);
            return new(report.Available?"LocalClientReportObserved":"LocalClientReportUnavailable",
                report.Available?report.Name:report.Name+" subtype is not implemented");
        }
    }
}
