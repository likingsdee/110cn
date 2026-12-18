using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalInformNoticeModule
{
    public static ImmutableArray<ushort> Opcodes { get; }=[495,469];
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in Opcodes)
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }
    internal static uint Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var notice=reader.U32();reader.End();return notice;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            uint notice=Read(packet.Body);
            await context.RecordResultAsync("LocalInformNoticeObserved",$"opcode={packet.Opcode}; notice={notice}; UI=NOT_OBSERVED");
            return new("LocalInformNoticeObserved","Notice display business is not implemented; no reply sent");
        }
    }
}
