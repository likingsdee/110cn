namespace Serve100.Protocol;

public sealed record LocalEquipmentInheritanceRequest(ushort SourceSlot,uint SourceTemplateId,ushort TargetSlot,uint TargetTemplateId,int PortableTemplateId);
public static class LocalEquipmentInheritancePackets
{
    public const ushort Opcode=1722;
    // Native100 FE8DE0..FE8F24 copies this packed 16B record. No list or verification tail.
    public static LocalEquipmentInheritanceRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16)throw new ProtocolException("Invalid equipment inheritance request length");
        var r=new PacketReader(body);
        var value=new LocalEquipmentInheritanceRequest(r.U16(),r.U32(),r.U16(),r.U32(),r.I32());r.End();
        if(value.SourceSlot is <3 or >120||value.TargetSlot is <3 or >120||value.SourceSlot==value.TargetSlot
            ||value.SourceTemplateId is 0 or >int.MaxValue||value.TargetTemplateId is 0 or >int.MaxValue||value.PortableTemplateId< -1)
            throw new ProtocolException("Invalid equipment inheritance references");
        return value;
    }
    // Registered 033CE8A2 -> 033A8EC0: common envelope then U16/U32/U16/U32.
    public static byte[] Succeeded(ushort source,uint sourceId,ushort target,uint targetId)
        =>new PacketWriter(13).U8(1).U16(source).U32(sourceId).U16(target).U32(targetId).Bytes();
}
