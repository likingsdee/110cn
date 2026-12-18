namespace Serve100.Protocol;

public sealed record LocalLevelTicketRequest(ushort Slot,byte List);
public static class LocalLevelTicketPackets
{
    public const ushort Opcode=410;
    // AF044 RVA04A42195..04A421CB: source slot U16 and inventory list U8.
    public static LocalLevelTicketRequest Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var request=new LocalLevelTicketRequest(reader.U16(),reader.U8());
        reader.End();return request;
    }
    // RVA033BA66A..033BA696: the successful callback consumes one old source,
    // adds a U32 EXP delta and adds U16 SP/TP deltas to both native skill pages.
    public static byte[] Accepted(LocalLevelTicketRequest request,uint experience,ushort sp,ushort tp)
        =>new PacketWriter(12).U8(1).U16(request.Slot).U8(request.List).U32(experience).U16(sp).U16(tp).Bytes();
    public static byte[] Rejected()=>[0,0,0];
}
