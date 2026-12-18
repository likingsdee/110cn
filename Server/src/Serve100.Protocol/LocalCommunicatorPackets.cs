namespace Serve100.Protocol;

public sealed record LocalCommunicatorDto(ushort Slot,byte List,uint Reserved,uint Action,uint Argument0,uint Argument1);
public static class LocalCommunicatorPackets
{
    // Native 03A04274 producer: no command echo, nineteen body bytes.
    public static LocalCommunicatorDto Read(ReadOnlySpan<byte> body)
    {
        var dto=LocalQuestTicketPackets.Read(body);
        Validate(dto);
        return new(dto.Slot,dto.List,dto.Reserved,dto.Action,dto.Argument0,dto.Argument1);
    }
    // Shared by standalone decoding and Host's already decoded C507 request.
    public static void Validate(LocalQuestTicketDto dto)
    {
        if(dto.List!=0||dto.Reserved!=0||dto.Action!=239||dto.Argument0!=0||dto.Argument1!=0)
            throw new ProtocolException("Unsupported stackable action507 fields");
    }
    // ACK507 common result/error prefix followed by slot/list/action. Action239
    // has neither a callback-map reader nor a conditional consumer tail.
    public static byte[] Accepted(ushort slot)=>new PacketWriter(8).U8(1).U16(slot).U8(0).U32(239).Bytes();
    public static byte[] Rejected(ushort slot)=>new PacketWriter(10).U8(0).U16(0).U16(slot).U8(0).U32(239).Bytes();
}
