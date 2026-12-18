namespace Serve100.Protocol;

public sealed record LocalMythologyTransformDto(byte List,ushort Slot,uint TemplateId,ushort SourceSlot);
public static class LocalMythologyTransformPackets
{
    public const ushort Opcode=1908;
    public static LocalMythologyTransformDto Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var result=new LocalMythologyTransformDto(reader.U8(),reader.U16(),reader.U32(),reader.U16());
        reader.End();return result;
    }
    // Native033C5298 reads list U8 and slot U16, then looks up the refreshed inventory.
    public static byte[] Succeeded(ushort slot)=>new PacketWriter(4).U8(1).U8(0).U16(slot).Bytes();
}
