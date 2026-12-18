using System.Buffers.Binary;
namespace Serve100.Protocol;

public static class LocalExperienceBookPackets
{
    // Native03B35790 sends opcode30 followed by the ordinary inventory slot U16.
    public static ushort Read(ReadOnlySpan<byte> body)
    {if(body.Length!=2)throw new ProtocolException("Experience book request must contain one U16 slot");return BinaryPrimitives.ReadUInt16LittleEndian(body);}
    // 033AF7E3..033AF813 reads slot,U8 kind,U32 award,U16,U16 after success.
    // Kind0 is EXP. Both U16 fields are ignored in that branch and remain zero.
    public static byte[] Accepted(ushort slot,uint award)=>new PacketWriter(12).U8(1).U16(slot).U8(0).U32(award).U16(0).U16(0).Bytes();
    public static byte[] Rejected()=>new PacketWriter(3).U8(0).U16(0).Bytes();
}
