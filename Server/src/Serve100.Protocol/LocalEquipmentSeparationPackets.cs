namespace Serve100.Protocol;

public static class LocalEquipmentSeparationPackets
{
    public const ushort Opcode=1739;

    public static (ushort Slot,uint TemplateId) Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        ushort slot=reader.U16();uint template=reader.U32();reader.End();
        if(slot>=0x8000||template is 0 or uint.MaxValue)
            throw new ProtocolException("Invalid separation item reference");
        return(slot,template);
    }

    // C1B772 A6EBB0 reads the retained target, then the returned fusion material.
    public static byte[] Succeeded(ushort targetSlot,uint target,ushort materialSlot,uint material)
        =>new PacketWriter(13).U8(1).U16(targetSlot).U32(target).U16(materialSlot).U32(material).Bytes();
}
