using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalOzmaPatternConverterPackets
{
    // Native sender 0087247E initializes 25 bytes and fills only four little-endian slots.
    public static (ushort DeviceSlot,ImmutableArray<ushort> MaterialSlots) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=25||body[..13].IndexOfAnyExcept((byte)0)>=0||body[19..23].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Ozma pattern conversion requires its complete native slot layout");
        return (BinaryPrimitives.ReadUInt16LittleEndian(body[23..]),
            [BinaryPrimitives.ReadUInt16LittleEndian(body[13..]),BinaryPrimitives.ReadUInt16LittleEndian(body[15..]),
             BinaryPrimitives.ReadUInt16LittleEndian(body[17..])]);
    }

    // 03386A20 reads the result slot, one U32 and the group discriminator.
    // The result object is looked up in inventory by slot after inventory synchronization.
    public static byte[] Success(ushort resultSlot,uint resultTemplate)
        =>new PacketWriter(8).U8(1).U16(resultSlot).U32(resultTemplate).U8(3).Bytes();
    public static byte[] Failure(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
