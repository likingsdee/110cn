using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalCargoTransportPackets
{
    public const ushort Opcode=549;
    // Matched C1B772AC client03540E5B..03540EFC: U16/U16/U8/U32.
    public static (ushort StoneSlot,ushort EquipmentSlot,bool Creature,uint CharacterSlot,byte Mode) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=9)throw new ProtocolException("Cargo transport549 requires exactly nine bytes");
        if(body[4]>2)throw new ProtocolException("Cargo transport549 mode is outside its native range");
        return(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),
            body[4]==1,BinaryPrimitives.ReadUInt32LittleEndian(body[5..]),body[4]);
    }
    // Consumer0353D090..0353D2B5 needs both list0 objects before moving to list12.
    public static byte[] Accepted(ushort source,ushort target,uint remaining,ushort destination,byte reason=0)
    {
        if(remaining>ushort.MaxValue)throw new ProtocolException("Cargo transport remaining count exceeds its native U16");
        if(reason is not (0 or 2))throw new ProtocolException("Unsupported cargo transport success reason");
        return new PacketWriter(10).U8(1).U16(source).U16(target).U16((ushort)remaining).U16(destination).U8(reason).Bytes();
    }
    public static byte[] Rejected(byte error)=>[0,error,0];
}
