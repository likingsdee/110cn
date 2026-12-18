using System.Buffers.Binary;
namespace Serve100.Protocol;
public static class LocalQualityBoxPackets
{
    public const ushort Opcode=81;
    public const ushort MythologyOpcode=1733;
    // The single-attribute mythology box uses its own request/result opcode.
    public const ushort MythologySingleOpcode=1826;
    // AF044 shared sender03B2D0C0 source15: U16 target/U32 template/U16 source/U16 mode.
    // The live client sends the ten-byte plaintext body with no trailing padding; the trailing
    // U16 is the request mode (0 for ordinary grade boxes) and doubles as the mythology
    // attribute ordinal on the mythology source's opcode81 request.
    public static (ushort TargetSlot,uint TargetTemplate,ushort SourceSlot,ushort Mode) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=10)throw new ProtocolException("Equipment modification81 requires ten bytes");
        return(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..]),BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
    }
    // AF044 mythology producer writes only U16 target/U16 source; the live client sends four bytes.
    public static (ushort TargetSlot,ushort SourceSlot) ReadMythology(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Equipment modification1733 requires four bytes");
        return(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
    }
    // The live client appends one U8 option ordinal to the same U16 target/U16 source pair and
    // numbers the four exclusive attributes from zero (`1A00030000` selects attribute 1).
    public static (ushort TargetSlot,ushort SourceSlot,byte Option) ReadMythologySingle(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5)throw new ProtocolException("Equipment modification1826 requires five bytes");
        return(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),body[4]);
    }
    // Consumer033BFDE0: result type2 selects dstr1700 (quality adjusted); type1 is resealing.
    public static byte[] Accepted(ushort source,uint remaining)=>new PacketWriter(9).U8(1).U16(source).U32(remaining).U16(2).Bytes();
    // 1733 success carries only the shared result byte and refreshes through N14 order.
    public static byte[] MythologyAccepted()=>[1];
    public static byte[] Rejected()=>new PacketWriter(3).U8(0).U16(19).Bytes();
}
