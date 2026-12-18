namespace Serve100.Protocol;
public static class LocalHpMpRecoveryPackets
{
    public static bool IsOrdinaryReport(ReadOnlySpan<byte> body)
    {
        _=LocalSevenBuffPackets.ReadKnownReport(body);
        return body[0]==1&&body[2]==4;
    }
}
