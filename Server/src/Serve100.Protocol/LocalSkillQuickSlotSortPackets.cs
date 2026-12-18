using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalSkillQuickSlotSortDto(byte[] NativePrefix,int NativeValue,uint NativeState,byte NativeMode,int Parameter,byte Context);

public static class LocalSkillQuickSlotSortPackets
{
    public static LocalSkillQuickSlotSortDto Read(ReadOnlySpan<byte> body)
    {
        // The matched sender raw-appends this whole packed structure AFTER the
        // native builder has reserved its separate outer 13-byte wire header.
        // Its leading 13 bytes and two native scalars are not routing authority.
        if(body.Length!=28 || body[21]>1 || body[27]!=0)
            throw new ProtocolException("Native skill quick-slot sort requires its 28-byte structure");
        return new(body[..13].ToArray(),BinaryPrimitives.ReadInt32LittleEndian(body[13..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[17..]),body[21],BinaryPrimitives.ReadInt32LittleEndian(body[22..]),body[26]);
    }
    // The registered success consumer reads a U32 result after the common flag.
    public static byte[] Accepted()=>[1,0,0,0,0];
    public static byte[] Rejected()=>[0,0,0];
}
