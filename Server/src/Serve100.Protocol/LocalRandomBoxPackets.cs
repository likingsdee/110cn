namespace Serve100.Protocol;

public sealed record LocalRandomBoxRequest(ushort SourceSlot,uint SourceTemplateId,ushort KeySlot,uint KeyTemplateId,ushort Count);

/// <summary>Matched C1122 mode0 keyed random-box request and native batch result.</summary>
public static class LocalRandomBoxPackets
{
    public static LocalRandomBoxRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=15)throw new ProtocolException("Random-box batch request must contain15 bytes");
        var reader=new PacketReader(body);
        byte mode=reader.U8();ushort source=reader.U16();uint sourceId=reader.U32();
        ushort key=reader.U16();uint keyId=reader.U32();ushort count=reader.U16();reader.End();
        if(mode!=0||source is 0 or ushort.MaxValue||key is 0 or ushort.MaxValue||source==key
            ||sourceId is 0 or uint.MaxValue||keyId is 0 or uint.MaxValue||sourceId==keyId||count is <1 or >100)
            throw new ProtocolException("Unsupported random-box mode or invalid source, key or count");
        // Actual bag categories, exact IDs and instance eligibility belong to the owner.
        return new(source,sourceId,key,keyId,count);
    }

    public static byte[] Opened(ushort sourceSlot,ushort keySlot,ushort count,IReadOnlyList<LocalCommerceItemView> rewards)
    {
        if(sourceSlot is 0 or ushort.MaxValue||keySlot is 0 or ushort.MaxValue||sourceSlot==keySlot
            ||count is <1 or >100||rewards.Count is <1 or >100)
            throw new ProtocolException("Invalid random-box committed result");
        // Native03390F00 consumes source and key before displaying the first list.
        // The intervening U16 has no observed consumer and is projected as zero;
        // the second list belongs to the separate double-reward path.
        var writer=new PacketWriter(15+153*rewards.Count).U8(1).U8(0).U8(0).U16(count)
            .U16(sourceSlot).U16(keySlot).U16((ushort)rewards.Count);
        foreach(var reward in rewards)
        {
            if(reward.Slot is 0 or ushort.MaxValue)throw new ProtocolException("Invalid random-box reward slot");
            writer.Raw(LocalEquipmentSelectionPackets.NativeRow(reward));
        }
        return writer.U16(0).U16(0).Bytes();
    }

    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
