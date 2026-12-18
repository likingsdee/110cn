namespace Serve100.Protocol;

public sealed record LocalQuestTicketDto(ushort Slot,byte List,uint Reserved,uint Action,uint Argument0,uint Argument1);

public static class LocalQuestTicketPackets
{
    public const ushort UseOpcode=507;
    public const ushort PreviewOpcode=1422;

    // AF044 native03A04274 and03A032F0: nineteen decoded body bytes,
    // without an opcode echo. Game owns action and resource qualification.
    public static LocalQuestTicketDto Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        var dto=new LocalQuestTicketDto(reader.U16(),reader.U8(),reader.U32(),reader.U32(),reader.U32(),reader.U32());
        reader.End();return dto;
    }

    // Mode0 of native0302C600 carries the source template, not its slot.
    public static uint ReadPreview(ReadOnlySpan<byte> body)=>LocalPastQuestsPackets.ReadPreview(body);

    // Native039EA3D0 reads slot/list/action after either common prefix. The
    // eleven quest-ticket actions have no callback reader or conditional tail.
    public static byte[] Accepted(LocalQuestTicketDto dto)
        =>new PacketWriter(8).U8(1).U16(dto.Slot).U8(dto.List).U32(dto.Action).Bytes();
    public static byte[] Rejected(LocalQuestTicketDto dto)
        =>new PacketWriter(10).U8(0).U16(0).U16(dto.Slot).U8(dto.List).U32(dto.Action).Bytes();
    public static byte[] PreviewResult(bool success)=>success?[1]:[0,0,0];
}
