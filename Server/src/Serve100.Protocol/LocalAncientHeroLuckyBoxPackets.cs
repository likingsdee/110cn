namespace Serve100.Protocol;

public sealed record LocalAncientHeroLuckyBoxRequest(byte Mode,ushort SourceSlot,uint SourceTemplateId,
    int SelectedBoxIndex,ReadOnlyMemory<byte> NativePrefix);

public sealed record LocalAncientHeroLuckyBoxReward(byte BoxType,byte ResultGrade,uint TemplateId,uint Count,
    uint LimitedTemplateId=0,uint LimitedCount=0);

/// <summary>Matched native C1829/C1830/C1831 and N1987; unrelated to keyed C1122 boxes.</summary>
public static class LocalAncientHeroLuckyBoxPackets
{
    public const ushort Client110OpenOpcode = 2039;

    public static LocalAncientHeroLuckyBoxRequest ReadOpen(ReadOnlySpan<byte> body)
    {
        if(body.Length!=24)throw new ProtocolException("Ancient hero lucky-box request must contain24 bytes");
        var reader=new PacketReader(body);
        // Native00652CBD/00654DA5 copy a stack struct including13 opaque bytes.
        // A real C1829 contains nonzero values here: neither padding nor authorization.
        byte[] prefix=reader.Raw(13).ToArray();
        byte mode=reader.U8();ushort slot=reader.U16();uint template=reader.U32();int selected=reader.I32();reader.End();
        ValidateSelection(mode,selected);
        if(slot is 0 or ushort.MaxValue||template is 0 or >int.MaxValue)
            throw new ProtocolException("Invalid ancient hero lucky-box source");
        return new(mode,slot,template,selected,prefix);
    }

    // Native 110CN C2039 producer (0x140d7b940 / caller 0x140dc15a0):
    // 13B opaque prefix + U8(mode: 0=single, 1=ten) + U16(slot) + U32(templateId) = 20B.
    public static LocalAncientHeroLuckyBoxRequest ReadClient110Open(ReadOnlySpan<byte> body)
    {
        if(body.Length!=20)throw new ProtocolException("110CN Danjin lucky-box C2039 request must contain 20 bytes");
        var reader=new PacketReader(body);
        byte[] prefix=reader.Raw(13).ToArray();
        byte mode=reader.U8();ushort slot=reader.U16();uint template=reader.U32();reader.End();
        if(mode>1||slot is 0 or ushort.MaxValue||template is 0 or >int.MaxValue)
            throw new ProtocolException("Invalid 110CN Danjin lucky-box source or mode");
        return new(mode,slot,template,0,prefix);
    }

    public static ReadOnlyMemory<byte> ReadFinish(ReadOnlySpan<byte> body)
    {
        // Both00652ED0 and00655655 copy exactly the13-byte opaque prefix, no item fields.
        ValidateWindowPrefix(body);
        return body.ToArray();
    }

    public static void ValidateWindowPrefix(ReadOnlySpan<byte> body)
    {
        // C1830 and C1831 copy the same size opaque stack prefix. Its contents aren't business inputs.
        if(body.Length!=13)throw new ProtocolException("Ancient hero lucky-box UI request must contain 13 bytes");
    }

    public static byte[] Opened(byte mode,int selectedBoxIndex,int treasureGauge,
        IReadOnlyList<LocalAncientHeroLuckyBoxReward> rewards)
    {
        ValidateSelection(mode,selectedBoxIndex);
        if(treasureGauge<0||rewards.Count!=(mode==0?1:10))
            throw new ProtocolException("Invalid ancient hero lucky-box committed result");
        //00659430 reads193 bytes after the shared success flag. The error field is
        // part of that fixed result structure, not the shared failure's U16 code.
        var writer=new PacketWriter(194).U8(1).U8(mode).I32(0).I32(selectedBoxIndex).I32(treasureGauge);
        foreach(var reward in rewards)
        {
            //00658E36/00658E3F decrement the two one-based enum values before lookup.
            //00658F33/00659077 pass the two counts straight to the icon setter:
            //the owner supplies final awarded quantities, including any proven bonus.
            if(reward.BoxType is <1 or >4||reward.ResultGrade is <1 or >4
                ||reward.TemplateId is 0 or >int.MaxValue||reward.Count is 0 or >int.MaxValue
                ||reward.LimitedTemplateId>int.MaxValue||reward.LimitedCount>int.MaxValue
                ||(reward.LimitedTemplateId==0)!=(reward.LimitedCount==0))
                throw new ProtocolException("Invalid ancient hero lucky-box reward row");
            writer.U8(reward.BoxType).U8(reward.ResultGrade).U32(reward.TemplateId).U32(reward.Count)
                .U32(reward.LimitedTemplateId).U32(reward.LimitedCount);
        }
        // Fixed10-row structure, including nine unused rows for a single open.
        return writer.Raw(new byte[(10-rewards.Count)*18]).Bytes();
    }

    // Native 110CN ACK 2039 consumer (0x140d7b510 -> UI 0x140dc0340 / 0x140dc0c10, result_item.xui):
    // U8(1) + 175B (0xAF) fixed struct = 176B total:
    //   U8(mode: 0=single, 1=ten) + I32(resultCode=0) + 10 * 17B
    //   where each 17B slot = U8(grade1Based: 1=grade b, 2=grade a, 3=grade s)
    //     + U32(item0=goods/bonus) + U32(item1=main graded reward with grade_ani/bomb_ani)
    //     + U32(count0) + U32(count1).
    public static byte[] Client110Opened(byte mode, IReadOnlyList<LocalAncientHeroLuckyBoxReward> rewards)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        if(mode>1||rewards.Count!=(mode==0?1:10))
            throw new ProtocolException("Invalid 110CN Danjin lucky-box committed result");
        var writer=new PacketWriter(176).U8(1).U8(mode).I32(0);
        foreach(var reward in rewards)
        {
            if(reward.ResultGrade is <1 or >4
                ||reward.TemplateId is 0 or >int.MaxValue||reward.Count is 0 or >int.MaxValue
                ||reward.LimitedTemplateId>int.MaxValue||reward.LimitedCount>int.MaxValue
                ||(reward.LimitedTemplateId==0)!=(reward.LimitedCount==0))
                throw new ProtocolException("Invalid 110CN Danjin lucky-box reward row");
            writer.U8(reward.ResultGrade)
                .U32(reward.LimitedTemplateId)
                .U32(reward.TemplateId)
                .U32(reward.LimitedCount)
                .U32(reward.Count);
        }
        return writer.Raw(new byte[(10-rewards.Count)*17]).Bytes();
    }

    //006596CE maps 210 to security mode, not an inventory-capacity error.
    //Ordinary rejection uses zero; its animation cleanup remains a separate UI concern.
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    //006593C0 consumes no further payload on either branch after the common result.
    public static byte[] Finished()=>[1];

    public static byte[] TreasureGauge(int value)
    {
        if(value<0)throw new ProtocolException("Invalid ancient hero lucky-box treasure gauge");
        return new PacketWriter(4).I32(value).Bytes();
    }

    private static void ValidateSelection(byte mode,int selected)
    {
        if(mode>1||selected<0||selected>9||(mode==0&&selected!=0))
            throw new ProtocolException("Unsupported ancient hero lucky-box mode or selection");
    }
}
