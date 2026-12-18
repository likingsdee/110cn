using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalAbaddonHpReport(ushort Kind,uint Actor,uint Monster,long Hp);
public static class LocalAbaddonMechanicsPackets
{
    // CF7800 copies twelve bytes. D155F0 displays [4] as clear and [0] as best;
    // D17330 interprets both as milliseconds. The last four bytes are not read
    // by this matched UI handler and remain zero, without assigning a meaning.
    public static byte[] Result(uint best,uint elapsed)
    {
        if(best>elapsed||elapsed>int.MaxValue)throw new ProtocolException("Abaddon result time exceeds its native signed display");
        return new PacketWriter(12).U32(best).U32(elapsed).U32(0).Bytes();
    }
    // CF7C10 copies 84 bytes; D15490 consumes code/count only. The remaining
    // 76 bytes are an opaque zero tail, not an Item119 or a fabricated core.
    public static byte[] Mailed(uint template,uint count)
    {
        if(template==0||count==0||count>int.MaxValue)throw new ProtocolException("Abaddon mailed item is invalid");
        return new PacketWriter(84).U32(template).U32(count).Raw(new byte[76]).Bytes();
    }
    public static LocalAbaddonHpReport ReadHp(ReadOnlySpan<byte> body)
    {
        if(body.Length!=18)throw new ProtocolException("Abaddon native HP report must be complete");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[6..]),BinaryPrimitives.ReadInt64LittleEndian(body[10..]));
    }
}
