namespace Serve100.Protocol;

public sealed record LocalPartyCreateRequest(byte KindRaw,byte TitleStyle,byte[] TitleBytes,
    byte Capacity,uint Dungeon,byte Difficulty,ushort DetailRaw6,byte DetailRaw8,
    byte SemiRaidType,ushort SemiRaidMode,byte OptionsRaw);

public static class LocalPartyCreatePackets
{
    // 04AC3E35..04AC3FBC: preset titles omit the complete length/title block.
    // Oculus's dedicated sender always uses preset0 and therefore 19+N bytes.
    public static LocalPartyCreateRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<15||body.Length>WireRules.MaximumFrameBytes)
            throw new ProtocolException("Party12 requires a complete bounded native body");
        var reader=new PacketReader(body);
        byte kind=reader.U8(),style=reader.U8();
        byte[] title=style==0?reader.Block(WireRules.MaximumFrameBytes-19).ToArray():[];
        var request=new LocalPartyCreateRequest(kind,style,title,reader.U8(),reader.U32(),reader.U8(),
            reader.U16(),reader.U8(),reader.U8(),reader.U16(),reader.U8());
        reader.End();return request;
    }
}
