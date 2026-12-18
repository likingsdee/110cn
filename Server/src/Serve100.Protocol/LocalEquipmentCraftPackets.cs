using System.Text;

namespace Serve100.Protocol;

public sealed record LocalEquipmentUpgradeRequest(byte Method,byte List,ushort Slot,uint TemplateId,short MaterialSlot,
    short ProtectionSlot,string DisplayName,short Npc,short NpcMaterialSlot);
public sealed record LocalEquipmentForgeRequest(byte List,ushort Slot,uint TemplateId,short MaterialSlot,string DisplayName,byte Mode);
public sealed record LocalEquipmentRemodelRequest(byte Space,ushort Slot,uint ItemId,short MaterialSlot);
public sealed record LocalEquipmentTextureRequest(ushort Slot,byte Texture,int PortableTemplateId);
public sealed record LocalEquipmentBeadRequest(byte SourceList,ushort SourceSlot,byte TargetList,ushort TargetSlot,int Selection);
public sealed record LocalEquipmentAmplifyBookRequest(byte Action,short TargetSlot,uint TargetItemId,short BookSlot,
    uint BookItemId,byte SelectedOption,string DisplayName);
public sealed record LocalEquipmentExpertEnchantRequest(ushort OwnerUserId,uint RecipeItemId,byte Count,
    byte EquipmentList,ushort EquipmentSlot,byte CardList,ushort CardSlot);
public readonly record struct LocalEquipmentUpgradeReward(short Slot,uint TemplateId,uint Count);
public sealed record LocalEquipmentUpgradeView(byte Method,byte List,ushort Slot,short MaterialSlot,uint MaterialRemaining,
    short AdditionalConsumableSlot,byte ConsumableKind,byte PreviousLevel,byte ResultCode,byte NewLevel)
{
    public short ExtraSlot { get; init; }=-1;
    public IReadOnlyList<LocalEquipmentUpgradeReward> Rewards { get; init; }=[];
    public short ProtectionSlot { get; init; }=-1;
    public uint ProtectionRemaining { get; init; }
    public byte Extra0 { get; init; }
    public byte Extra1 { get; init; }
}

/// <summary>Native100 equipment crafting bodies. These are decoded bodies without cipher padding.</summary>
public static class LocalEquipmentCraftPackets
{
    public const ushort UpgradeOpcode=80,ForgeOpcode=430,BeadOpcode=272,AmplifyBookOpcode=205,ExpertEnchantOpcode=593,RemodelOpcode=1734;
    private static readonly Encoding TextEncoding=CreateEncoding();
    // C1538 sender014C0320..014C0394: U16 slot, U8 texture, I32 portable
    // template ID. The ordinary merchant window initializes it to -1.
    public static LocalEquipmentTextureRequest ReadTexture(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (7 or 8))throw new ProtocolException("Invalid equipment texture request length");
        var r=new PacketReader(body);var result=new LocalEquipmentTextureRequest(r.U16(),r.U8(),r.I32());
        if(result.Texture>4||r.Remaining>0&&r.U8()!=0)throw new ProtocolException("Invalid equipment texture request");
        r.End();return result;
    }
    // Registered0000AF50 ->014BECA0 consumes only the common success/error envelope.
    public static byte[] TextureSucceeded()=>[1];
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}

    // SHA256 AF044678...4507E, base 140000000: senders 03B2F07D..03B2F1CE,
    // 03B2AC12..03B2ACE2 and 040924F6..0409256E. Names use the existing GBK contract.
    // Reference DLL951DED... parses cipher-aligned views; that padding is not an application field.
    public static LocalEquipmentUpgradeRequest ReadUpgrade(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        var method=r.U8();var list=r.U8();var slot=r.U16();var id=r.U32();
        var material=unchecked((short)r.U16());var protection=unchecked((short)r.U16());var name=Name(ref r);
        var result=new LocalEquipmentUpgradeRequest(method,list,slot,id,material,protection,name,unchecked((short)r.U16()),unchecked((short)r.U16()));
        r.End();return result;
    }
    public static LocalEquipmentForgeRequest ReadForge(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var list=r.U8();var slot=r.U16();var id=r.U32();var material=unchecked((short)r.U16());
        var result=new LocalEquipmentForgeRequest(list,slot,id,material,Name(ref r),r.U8());r.End();return result;
    }
    // Native1734 reads space/slot/item/material and pads the plain body to the
    // cipher block with zero bytes. Both the unpadded and aligned forms occur.
    public static LocalEquipmentRemodelRequest ReadRemodel(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var space=r.U8();var slot=r.U16();var id=r.U32();var material=unchecked((short)r.U16());
        if(space is not (0 or 3) || id==0)throw new ProtocolException("Unsupported equipment remodel request");
        if(r.Remaining>0 && r.Raw(r.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Unexpected field tail");
        return new(space,slot,id,material);
    }
    public static LocalEquipmentBeadRequest ReadBead(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var result=new LocalEquipmentBeadRequest(r.U8(),r.U16(),r.U8(),r.U16(),r.I32());r.End();return result;
    }
    // Native205 reads action, target slot/item, book slot/item and the selected
    // attribute. Only the random upgrade action (2) carries a display name.
    public static LocalEquipmentAmplifyBookRequest ReadAmplifyBook(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var action=r.U8();var targetSlot=unchecked((short)r.U16());var targetId=r.U32();
        var bookSlot=unchecked((short)r.U16());var bookId=r.U32();var option=r.U8();var name=action==2?Name(ref r):"";
        if(action>2)throw new ProtocolException("Amplification book action is unsupported");
        if(r.Remaining>0 && r.Raw(r.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Unexpected field tail");
        return new(action,targetSlot,targetId,bookSlot,bookId,option,name);
    }
    // Native03157667..031577A7 writes owner/recipe/two input entries/list/slot/list/slot.
    // 0315775A writes the literal2; Count counts inputs, not repeated enchant attempts.
    // 593 is the enchanter store path; parsing it does not authorize a standalone card use.
    public static LocalEquipmentExpertEnchantRequest ReadExpertEnchant(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var result=new LocalEquipmentExpertEnchantRequest(r.U16(),r.U32(),r.U8(),r.U8(),r.U16(),r.U8(),r.U16());
        r.End();if(result.Count!=2)throw new ProtocolException("Expert enchant requires its two native input entries");return result;
    }
    private static string Name(ref PacketReader r)
    {
        var bytes=r.Block(512);if(bytes.IndexOf((byte)0)>=0)throw new ProtocolException("Equipment name contains NUL");
        try{return TextEncoding.GetString(bytes);}catch(DecoderFallbackException){throw new ProtocolException("Equipment name is not valid GBK");}
    }

    // Native80 consumer033C6B40 reads this 27-byte fixed form, adding a count and 10-byte
    // rows only for result3. Its inventory mutations require ACK before authoritative refresh.
    // The optional extra slot and final flags remain opaque. Defaults match reference raw IL.
    public static byte[] Upgraded(LocalEquipmentUpgradeView view)
    {
        if(view.PreviousLevel>31 || view.NewLevel>31 || view.ResultCode>3 || view.ConsumableKind>1
            || view.MaterialRemaining>int.MaxValue || view.ProtectionRemaining>int.MaxValue
            || view.Rewards.Count>byte.MaxValue || (view.ResultCode!=3 && view.Rewards.Count!=0))
            throw new ProtocolException("Invalid equipment upgrade response");
        var w=new PacketWriter().U8(1).U8(view.Method).U16(unchecked((ushort)view.MaterialSlot)).U32(view.MaterialRemaining)
            .U16(unchecked((ushort)view.AdditionalConsumableSlot)).U8(view.ConsumableKind).U8(view.PreviousLevel).U8(view.ResultCode)
            .U8(view.NewLevel).U8(view.List).U16(view.Slot).U16(unchecked((ushort)view.ExtraSlot));
        if(view.ResultCode==3)
        {
            w.U8((byte)view.Rewards.Count);
            foreach(var reward in view.Rewards)
            {
                if(reward.Slot<0 || reward.TemplateId==0 || reward.Count==0 || reward.Count>int.MaxValue)
                    throw new ProtocolException("Invalid equipment destruction return");
                w.U16((ushort)reward.Slot).U32(reward.TemplateId).U32(reward.Count);
            }
        }
        return w.U16(unchecked((ushort)view.ProtectionSlot)).U32(view.ProtectionRemaining).U8(view.Extra0).U8(view.Extra1).Bytes();
    }
    // Native0003248C/00032496 registers430 to03955DB0. Reads03955E76..03955ED0
    // match the reference raw IL. The consumer mutates the old material/target: ACK precedes refresh.
    // Static matching does not constitute an observed client UI result.
    public static byte[] Forged(byte list,ushort slot,short materialSlot,uint remaining,byte previousLevel,bool succeeded,byte newLevel)
    {
        if(previousLevel>8 || newLevel>8 || remaining>int.MaxValue || (succeeded?newLevel!=previousLevel+1:newLevel!=previousLevel))
            throw new ProtocolException("Invalid equipment forge response");
        return new PacketWriter().U8(1).U16(unchecked((ushort)materialSlot)).U32(remaining).U8(previousLevel)
            .U8(succeeded?(byte)0:(byte)1).U8(newLevel).U8(list).U16(slot).Bytes();
    }
    // Native430 mode1 is the fixed forge-ticket path.039560A7 applies the returned
    // level directly; the ordinary mode0 +1 contract above remains unchanged.
    public static byte[] ForgedTicket(byte list,ushort slot,short materialSlot,uint remaining,byte previousLevel,byte newLevel,bool succeeded=true)
    {
        if(previousLevel>8||newLevel>8||remaining>int.MaxValue||materialSlot<0||list is not (0 or 3)
            || (succeeded?newLevel<=previousLevel:newLevel!=previousLevel))
            throw new ProtocolException("Invalid fixed forge-ticket response");
        return new PacketWriter().U8(1).U16((ushort)materialSlot).U32(remaining).U8(previousLevel).U8(succeeded?(byte)0:(byte)1).U8(newLevel).U8(list).U16(slot).Bytes();
    }
    // Native ACK272033A79D0 reads only target list/slot. Reference sends target/source updates first.
    public static byte[] BeadSucceeded(byte targetList,ushort targetSlot)=>new PacketWriter().U8(1).U8(targetList).U16(targetSlot).Bytes();
    // Native ACK205 writes action, book slot/remaining, target slot/attribute and
    // the random upgrade level only for the consume action.
    public static byte[] AmplifyBooked(byte action,short bookSlot,uint bookRemaining,short targetSlot,byte amplifyType,byte upgradeLevel)
    {
        if(action>2 || bookSlot<0 || targetSlot<0 || bookRemaining>int.MaxValue || amplifyType is <1 or >4 || upgradeLevel>31)
            throw new ProtocolException("Invalid amplification book response");
        var w=new PacketWriter().U8(1).U8(action).U16(unchecked((ushort)bookSlot)).U32(bookRemaining)
            .U16(unchecked((ushort)targetSlot)).U8(amplifyType).U16(0);
        if(action==2)w.U8(upgradeLevel);
        return w.Bytes();
    }
    // ACK593 -> 033C8F40. The 100 consumer reads experience and opaque without applying them.
    // 030BA780 applies durability, level and a newly unlocked rarity.
    public static byte[] ExpertEnchanted(bool succeeded,uint experience,byte opaque,int durability,int level,int rarity)
    {
        if(durability<0 || level is <1 or >11 || rarity is < -1 or > byte.MaxValue)
            throw new ProtocolException("Invalid enchanter-store response");
        return new PacketWriter().U8(1).U8(succeeded?(byte)1:(byte)0).U32(experience).U8(opaque).I32(durability).I32(level).I32(rarity).Bytes();
    }
    public static byte[] Rejected(ushort error=19)=>new PacketWriter().U8(0).U16(error).Bytes();
}
