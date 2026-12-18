namespace Serve100.Protocol;
public sealed record LocalCharacterServiceView(uint ExpiresAt,byte Used);
public static class LocalCharacterServicePackets
{
    public static byte[] Snapshot(IReadOnlyList<LocalCharacterServiceView> services)
    {
        if(services.Count!=8||services.Any(row=>row is null))throw new ProtocolException("Service snapshot requires exactly eight rows");
        var writer=new PacketWriter(77).U8(1).U16(1).U16(0);
        foreach(var row in services)
        {
            // Native 037E65F0 copies 74B. Verified consumers skip this opaque
            // prefix; keep local default zero rather than inventing its meaning.
            writer.U32(0).U32(row.ExpiresAt).U8(row.Used);
        }
        return writer.Bytes();
    }
    public static void ReadAutomaticRepair(ReadOnlySpan<byte> body)
    {
        if(!body.SequenceEqual(new byte[]{0,255,255,255,255,1,0}))throw new ProtocolException("Automatic repair must match the native seven-byte all-equipment request");
    }
}
