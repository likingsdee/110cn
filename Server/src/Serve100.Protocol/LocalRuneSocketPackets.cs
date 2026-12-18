namespace Serve100.Protocol;

public sealed record LocalRuneEquipRequest(ushort Socket,ushort SourceSlot,uint TemplateId);
public sealed record LocalTalismanRerollRequest(ushort TargetSlot,uint TargetTemplate,ushort SourceSlot);
public static class LocalRuneSocketPackets
{
    public const ushort RerollOpcode=1818;
    public static LocalTalismanRerollRequest ReadReroll(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        // The window copies a 21-byte structure. Its first 13 bytes are opaque.
        reader.Raw(13);
        var request=new LocalTalismanRerollRequest(reader.U16(),reader.U32(),reader.U16());
        reader.End();return request;
    }
    public static byte[] RerollAccepted()=>[1];
    public static LocalRuneEquipRequest ReadEquip(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var request=new LocalRuneEquipRequest(reader.U16(),reader.U16(),reader.U32());reader.End();return request;
    }
    public static ushort ReadUnequip(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);ushort socket=reader.U16();reader.End();return socket;}
    // Native F14110 reads U16 socket and an opaque U32. Zero is this server's reserved-field policy.
    public static byte[] Equipped(ushort socket)=>new PacketWriter(7).U8(1).U16(socket).U32(0).Bytes();
    public static byte[] Unequipped(ushort socket)=>new PacketWriter(3).U8(1).U16(socket).Bytes();
    public static byte[] Rejected()=>[0,0,0];
}
