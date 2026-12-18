using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalSirocoConverterPackets
{
    // 007FA7E0 packs three equipment slots, the converter slot and the selected set.
    public static (ushort DeviceSlot,ImmutableArray<ushort> MaterialSlots,ushort Set) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=23||body[..13].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Siroco conversion requires its complete native slots and set");
        ushort set=BinaryPrimitives.ReadUInt16LittleEndian(body[21..]);
        if(set is <1 or >5)throw new ProtocolException("Siroco conversion requires a listed set");
        return (BinaryPrimitives.ReadUInt16LittleEndian(body[19..]),
            [BinaryPrimitives.ReadUInt16LittleEndian(body[13..]),BinaryPrimitives.ReadUInt16LittleEndian(body[15..]),
             BinaryPrimitives.ReadUInt16LittleEndian(body[17..])],set);
    }

    public static byte[] Success(ushort resultSlot,uint resultTemplate,ushort set)
        =>new PacketWriter(9).U8(1).U16(resultSlot).U32(resultTemplate).U16(set).Bytes();
    public static byte[] Failure(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
