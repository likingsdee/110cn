namespace Serve100.Protocol;

public sealed record LocalItemTransformationDto(byte List,ushort Slot,uint TemplateId,ushort SourceSlot);
public static class LocalItemTransformationPackets
{
    public const ushort Opcode=874;
    public static LocalItemTransformationDto Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var result=new LocalItemTransformationDto(reader.U8(),reader.U16(),reader.U32(),reader.U16());
        reader.End();return result;
    }
    // Native033C4F9B consumes mode first, then list/slot for mode0 and looks
    // up the already refreshed result inventory. No item core follows the ACK.
    public static byte[] Succeeded(byte list,ushort slot)=>new PacketWriter(5).U8(1).U8(0).U8(list).U16(slot).Bytes();
    public static byte[] Rejected(ushort error=22)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
