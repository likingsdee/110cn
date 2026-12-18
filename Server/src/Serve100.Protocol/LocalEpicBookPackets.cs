namespace Serve100.Protocol;

public static class LocalEpicBookPackets
{
    public const ushort Opcode=1140;
    // 0341EC77 registers 033FA010. Mode zero clears the book, then each pair
    // sets an absolute count in the map consumed by the epic book window.
    public static byte[] Snapshot(IReadOnlyDictionary<uint,int> counts)
    {
        var writer=new PacketWriter().U8(0).I32(counts.Count);
        foreach(var (piece,count) in counts.OrderBy(pair=>pair.Key))
        {
            if(piece is 0 or >int.MaxValue||count<=0)throw new ProtocolException("Invalid epic book row");
            writer.U32(piece).I32(count);
        }
        return writer.Bytes();
    }
}
