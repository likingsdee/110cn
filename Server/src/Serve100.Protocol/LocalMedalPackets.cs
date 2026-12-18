namespace Serve100.Protocol;

public sealed record LocalMedalGemEquipRequest(uint MedalTemplateId,ushort GemSlot,uint GemTemplateId,byte SocketIndex);

public static class LocalMedalPackets
{
    public const ushort EquipGemOpcode=823;
    // C823: medalTemplateId U32 / gemSlot U16 / gemTemplateId U32 / socketIndex U8 (11B, optional zero tail to 12B).
    public static LocalMedalGemEquipRequest ReadEquipGem(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (11 or 12))throw new ProtocolException("Invalid medal gem equip request length");
        var reader=new PacketReader(body);
        uint medal=reader.U32();ushort gemSlot=reader.U16();uint gem=reader.U32();byte socket=reader.U8();
        if(reader.Remaining>0&&reader.Raw(reader.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Unexpected medal gem equip request tail");
        if(medal is 0 or uint.MaxValue||gem is 0 or uint.MaxValue||gemSlot is <56 or >111||socket>=4)
            throw new ProtocolException("Invalid medal gem equip request fields");
        return new(medal,gemSlot,gem,socket);
    }
    // Native ACK823 (0x34CBA50): success is single byte 1; failure is 0 + error U16.
    public static byte[] EquipGemSucceeded()=>[1];
    public static byte[] EquipGemRejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    // NOTI13 and NOTI14: list38 / count U16 / ordinary core rows.
    // Native100 inventory38: equipment medals0..55, stackable guardian gems56..111.
    public static byte[] Inventory(IReadOnlyList<LocalBagItemView> medals)
    {
        if(medals.Count>112||medals.Select(row=>row.Slot).Distinct().Count()!=medals.Count
            ||medals.Any(row=>row.Equipment?row.Slot>55:row.Slot is <56 or >111))
            throw new ProtocolException("Medal inventory requires equipment slots0..55 or guardian-gem stack slots56..111");
        var writer=new PacketWriter(3+153*medals.Count).U8(38).U16(checked((ushort)medals.Count));
        foreach(var row in medals.OrderBy(row=>row.Slot))writer.Raw(LocalAssetsPackets.ItemRow(row));
        return writer.Bytes();
    }
}
