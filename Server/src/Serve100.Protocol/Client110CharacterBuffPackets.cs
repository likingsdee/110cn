namespace Serve100.Protocol;

public static class Client110CharacterBuffPackets
{
    public const ushort AddOpcode = 473, RemoveOpcode = 474;

    // N473 uses absolute rows. A zero timer selects the untimed branch, not a
    // premium service's remaining seconds. N474 removes only the named rows.
    public static byte[] AddUntimed(ReadOnlySpan<uint> ids) => Rows(ids, add: true);
    public static byte[] Remove(ReadOnlySpan<uint> ids) => Rows(ids, add: false);

    private static byte[] Rows(ReadOnlySpan<uint> ids, bool add)
    {
        if (ids.Length is 0 or > byte.MaxValue)
            throw new ProtocolException("Invalid character buff count");
        var writer = new PacketWriter(1 + ids.Length * (add ? 16 : 4)).U8((byte)ids.Length);
        foreach (uint id in ids)
        {
            if (id is 0 or > int.MaxValue) throw new ProtocolException("Invalid character buff id");
            writer.U32(id);
            if (add) writer.U32(0).U32(0).U32(0);
        }
        return writer.Bytes();
    }
}
