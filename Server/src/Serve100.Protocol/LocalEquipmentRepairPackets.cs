namespace Serve100.Protocol;

public sealed record LocalEquipmentRepairRequest(byte List,ushort Slot,ushort Npc,ushort Mode,byte Quick);
public static class LocalEquipmentRepairPackets
{
    public static LocalEquipmentRepairRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new ProtocolException("Native NPC equipment repair requires all eight bytes");
        var reader=new PacketReader(body);
        var request=new LocalEquipmentRepairRequest(reader.U8(),reader.U16(),reader.U16(),reader.U16(),reader.U8());reader.End();
        if(request.List is not (0 or 3))throw new ProtocolException("Equipment repair inventory is unsupported");
        return request;
    }
    public static byte[] Repaired(uint gold,byte list,ushort slot)=>new PacketWriter().U8(1).U32(gold).U8(list).U16(slot).U16(0).Bytes();
}
