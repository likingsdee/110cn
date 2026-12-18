using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110PacketStatisticsTests
{
    private const string CapturedBodyHex =
        "B3063E0100001200190103002B008C000000250064000000C3025A0002002D004B0000001500390005001906380014001B0036000400AF0324000000" +
        "1A001D000200DC071A0002004800160000001000150000004500150000000F0015000000460015000000130011004800DE0608000000B10105000000" +
        "2C0005000000780004000000170004001800100104000300100804000000020604000100A00004000100400003002700FB0103000000810303000000" +
        "0400020062021300110048004000030027000100020025001700040018001906380014001206020012000300010006001500390005001B0036000400" +
        "100104000300120019010300C3025A0002001A001D000200DC071A000200A00004000100020604000100780004000000FB0103000000B70103000000" +
        "DB05020000001000150000009A02020000002500640000000200020000004500150000002B008C0000004600150000004800160000000F0015000000" +
        "5005640601000E00450460002600A90205000D0023021A00190222020000240008010100F308AC000100F208AC0069006700A600010027008C000A00" +
        "78008900010025007D00000002007100B1001D00640002001E0064000100030064000100310260000F00690049000100C6064200010066003A000800" +
        "18003A000F0017003A000C0005002E0000001F002E000100EE062A00000005012A0001007F0922000200FA0322000100D9081F00010080091F002B00" +
        "1B001900CA0002007100B1007C000200A00020000400760056010D007500F208AC0069000E0045046000010002005800B80103004200130002003D00" +
        "15000D003A0080091F002B00800801002A00330501002A0046001B0027004200080027007F0001002600B907010025000D0023021A00890702001100" +
        "310260000F0018003A000F0017003A000C006C0005000A0027008C000A0066003A0008002600A90205007801060005001E0701000400730019000400";

    public static async Task CapturedStatisticsAreObservedWithoutReplyOrMutation()
    {
        var route = Client110PacketStatisticsModule.Routes().Single();
        Check.Equal(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 1560), route.Key);

        await using var session = new GameSession(8, new RejectSessionCommands());
        var snapshot = session.Snapshot;
        var records = new List<RouteResult>();
        int replies = 0;
        var context = new RouteContext(session,
            (_, _) => { replies++; return ValueTask.CompletedTask; },
            (outcome, detail) => { records.Add(new(outcome, detail)); return ValueTask.CompletedTask; })
        {
            Client110Bridge = true
        };

        var body = Convert.FromHexString(CapturedBodyHex);
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1560, 1293, false, body, []);
        var observed = await route.Value.HandleAsync(packet, context, CancellationToken.None);
        Check.Equal("Client110PacketStatisticsObserved", observed.Outcome);
        Check.Equal("cmd-count-rows=30; cmd-metric-rows=30; notification-count-rows=30; notification-metric-rows=30", observed.Detail);

        foreach (int badLength in new[] { 0, 719, 721 })
        {
            var malformed = packet with { Body = new byte[badLength] };
            var rejected = await route.Value.HandleAsync(malformed, context, CancellationToken.None);
            Check.Equal("Client110PacketStatisticsRejected", rejected.Outcome);
        }

        Check.Equal(4, records.Count);
        Check.Equal(0, replies);
        Check.Equal(snapshot, session.Snapshot);
    }

    private sealed class RejectSessionCommands : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => throw new InvalidOperationException("Packet statistics must not reach the session executor");
    }
}
