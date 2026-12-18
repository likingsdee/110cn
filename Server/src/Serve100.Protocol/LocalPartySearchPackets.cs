namespace Serve100.Protocol;

public sealed record LocalPartySearchRequest(ushort Requester,byte Kind,uint Raw0,uint Raw1,int Raw2,
    ushort Group,ushort Channel,ushort Character,byte JobRaw,ushort Page,byte Sort,byte Direction,
    byte MyChannel,byte ReadyOnly,byte SemiRaidType,byte Roles,byte[] TitleBytes);

public static class LocalPartySearchPackets
{
    public const ushort Opcode=1396;
    // RaidtypePartyMatchingListWindow::updatePartyList, RVA02203DB6..02203F06.
    public static LocalPartySearchRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=62)throw new ProtocolException("Party search requires exactly 62 bytes");
        var reader=new PacketReader(body);
        var request=new LocalPartySearchRequest(reader.U16(),reader.U8(),reader.U32(),reader.U32(),reader.I32(),
            reader.U16(),reader.U16(),reader.U16(),reader.U8(),reader.U16(),reader.U8(),reader.U8(),
            reader.U8(),reader.U8(),reader.U8(),reader.U8(),[]);
        var title=body[30..];int end=title.IndexOf((byte)0);
        if(end<0||title[end..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Party search title requires a zero-padded native 32-byte string");
        return request with {TitleBytes=title[..end].ToArray()};
    }
    // ACK033B6E00: success has no tail; failure consumes one byte after common error U16.
    public static byte[] Reply(bool accepted)=>accepted?[1]:[0,0,0,0];

    // N9's second U16 is the total page count, not the requested page or the
    // membership-only sentinel9999. Native UI caches three ten-row pages.
    public static byte[] List(ushort pages,IReadOnlyList<byte[]> memberPackets)
    {
        if(pages>=9999||memberPackets.Count>30||pages==0&&memberPackets.Count!=0)
            throw new ProtocolException("Party search requires a bounded native page window");
        var writer=new PacketWriter().U16(checked((ushort)memberPackets.Count)).U16(pages);
        foreach(var body in memberPackets)
        {
            if(body.Length<12||body[0]!=1||body[1]!=0||body[9]!=0)
                throw new ProtocolException("Party search requires complete single-row N9 member packets");
            writer.Raw(body.AsSpan(4));
        }
        return writer.Bytes();
    }
}
