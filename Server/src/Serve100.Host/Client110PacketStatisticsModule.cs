using Serve100.Protocol;

namespace Serve100.Host;

public static class Client110PacketStatisticsModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1560), new StatisticsHandler());
    }

    private sealed class StatisticsHandler : IFrameHandler
    {
        private const int GroupCount = 4;
        private const int RowsPerGroup = 30;
        private const int RowSize = 3 * sizeof(ushort);
        private const int GroupSize = RowsPerGroup * RowSize;
        private const int BodySize = GroupCount * GroupSize;

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = packet.Body.Length == BodySize
                ? new RouteResult("Client110PacketStatisticsObserved",
                    $"cmd-count-rows={CountRows(packet.Body, 0)}; cmd-metric-rows={CountRows(packet.Body, 1)}; " +
                    $"notification-count-rows={CountRows(packet.Body, 2)}; notification-metric-rows={CountRows(packet.Body, 3)}")
                : new RouteResult("Client110PacketStatisticsRejected",
                    $"Expected {BodySize} bytes, received {packet.Body.Length}");
            await context.RecordResultAsync(result.Outcome, result.Detail);
            return result;
        }

        private static int CountRows(byte[] body, int group)
        {
            var rows = body.AsSpan(group * GroupSize, GroupSize);
            int count = 0;
            for (int offset = 0; offset < rows.Length; offset += RowSize)
                if (rows.Slice(offset, RowSize).IndexOfAnyExcept((byte)0) >= 0)
                    count++;
            return count;
        }
    }
}
