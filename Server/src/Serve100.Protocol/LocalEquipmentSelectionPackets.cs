using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalEquipmentSelectionRandomRequest(byte List,ushort Slot,uint TemplateId,int Mode);
public sealed record LocalEquipmentSelectionApplyRequest(ushort Slot,uint TemplateId);
public sealed record LocalEquipmentSelectionSelectRequest(byte List,ushort Slot,ushort MaterialSlot,byte AbilityId);
public sealed record LocalEquipmentSelectionTransferRequest(byte SourceList,ushort SourceSlot,byte TargetList,ushort TargetSlot);

/// <summary>Matched C1B772 native selection commands and the paired local inventory bridge.</summary>
public static class LocalEquipmentSelectionPackets
{
    public const ushort RandomOpcode=1854,ApplyOpcode=1855,SelectOpcode=1921,TransferOpcode=1922;
    // Native senders396420/396560/396500/3965C0. Only cipher zero padding is tolerated.
    public static LocalEquipmentSelectionRandomRequest ReadRandom(ReadOnlySpan<byte> body)
    {
        BodyLength(body,11);
        var r=new PacketReader(body);var result=new LocalEquipmentSelectionRandomRequest(r.U8(),r.U16(),r.U32(),r.I32());
        Target(result.List,result.Slot);Template(result.TemplateId);
        if(result.Mode is <0 or >2)throw new ProtocolException("Invalid equipment selection mode");
        Tail(ref r);return result;
    }
    public static LocalEquipmentSelectionApplyRequest ReadApply(ReadOnlySpan<byte> body)
    {
        BodyLength(body,6);
        var r=new PacketReader(body);var result=new LocalEquipmentSelectionApplyRequest(r.U16(),r.U32());
        Slot(result.Slot);Template(result.TemplateId);Tail(ref r);return result;
    }
    public static LocalEquipmentSelectionSelectRequest ReadSelect(ReadOnlySpan<byte> body)
    {
        BodyLength(body,6);
        var r=new PacketReader(body);var result=new LocalEquipmentSelectionSelectRequest(r.U8(),r.U16(),r.U16(),r.U8());
        Target(result.List,result.Slot);Slot(result.MaterialSlot);Tail(ref r);return result;
    }
    public static LocalEquipmentSelectionTransferRequest ReadTransfer(ReadOnlySpan<byte> body)
    {
        BodyLength(body,6);
        var r=new PacketReader(body);var result=new LocalEquipmentSelectionTransferRequest(r.U8(),r.U16(),r.U8(),r.U16());
        Target(result.SourceList,result.SourceSlot);Target(result.TargetList,result.TargetSlot);Tail(ref r);return result;
    }
    private static void Target(byte list,ushort slot)
    {if(list is not (0 or 3))throw new ProtocolException("Invalid equipment selection list");Slot(slot);}
    private static void Slot(ushort slot)
    {if(slot>=0x8000)throw new ProtocolException("Invalid equipment selection slot");}
    private static void Template(uint id)
    {if(id is 0 or uint.MaxValue)throw new ProtocolException("Invalid equipment selection template");}
    private static void BodyLength(ReadOnlySpan<byte> body,int nativeLength)
    {if(body.Length!=nativeLength&&body.Length!=((nativeLength+3)&~3))throw new ProtocolException("Invalid equipment selection request length");}
    private static void Tail(ref PacketReader reader)
    {if(reader.Remaining>0&&reader.Raw(reader.Remaining).IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Unexpected field tail");}

    // ACK3913B0 reads four lane IDs and I32 mode;391D20 has no successful tail.
    public static byte[] RandomSucceeded(ReadOnlySpan<byte> abilities,int mode)
    {
        if(abilities.Length!=4||mode is <0 or >2)throw new ProtocolException("Invalid equipment selection result");
        return new PacketWriter(9).U8(1).Raw(abilities).I32(mode).Bytes();
    }
    public static byte[] ApplySucceeded()=>[1];
    // ACK391AF0/391F60 require I32 result0 after the common success byte.
    public static byte[] MutationSucceeded()=>[1,0,0,0,0];
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();

    public static byte[] NativeRow(LocalBagItemView row)
    {
        if(!row.Equipment&&(HasAbilities(row.SelectionAbilities)||row.FusionSource!=0||row.Inherited||row.EpicExchangeInstance||row.DisjointRestricted||row.BanTransportStone))
            throw new ProtocolException("Equipment state on an ordinary stackable");
        return NativeCore(LocalAssetsPackets.ItemPrefix(row),row.SelectionAbilities,row.FusionSource,row.Inherited,
            row.EpicExchangeInstance,row.DisjointRestricted,row.BanTransportStone,row.CompletedTrades);
    }
    public static byte[] NativeRow(LocalCommerceItemView row)
        =>NativeCore(LocalCommercePackets.Item119(row),row.SelectionAbilities,row.FusionSource,row.Inherited,
            row.EpicExchangeInstance,row.DisjointRestricted,row.BanTransportStone,row.CompletedTrades);
    public static LocalCommerceItemView CommerceView(LocalBagItemView row)
    {
        if(!row.Equipment&&(HasAbilities(row.SelectionAbilities)||row.FusionSource!=0||row.Inherited||row.EpicExchangeInstance||row.DisjointRestricted||row.BanTransportStone))
            throw new ProtocolException("Equipment state on an ordinary stackable");
        return new(row.Slot,row.TemplateId,row.CountOrQuality,row.Durability,LocalAssetsPackets.ItemPrefix(row))
            {SelectionAbilities=row.SelectionAbilities?.ToArray(),FusionSource=row.FusionSource,Inherited=row.Inherited,
                EpicExchangeInstance=row.EpicExchangeInstance,DisjointRestricted=row.DisjointRestricted,
                BanTransportStone=row.BanTransportStone,CompletedTrades=row.CompletedTrades};
    }
    internal static byte[] NativeCore(byte[] prefix,byte[]? abilities,uint fusionSource,bool inherited=false,
        bool epicExchange=false,bool disjointRestricted=false,bool banTransport=false,int completedTrades=0)
    {
        if(prefix.Length!=119||BinaryPrimitives.ReadUInt16LittleEndian(prefix)>=0x8000||fusionSource>int.MaxValue)
            throw new ProtocolException("Invalid original inventory item slot, core or fusion source");
        if(completedTrades is <0 or >15)
            throw new ProtocolException("Invalid original inventory item completed trade count");
        var native=new byte[153];
        prefix.CopyTo(native,0);
        // C1B772: 038EF049 reads Core120 into CreateData+DA;
        // 030DF180 imports it into item+679. Core13 remains the seal flag.
        native[120]=(byte)completedTrades;
        if(fusionSource!=0)
        {
            native[0x7b]=4;
            BinaryPrimitives.WriteUInt32LittleEndian(native.AsSpan(0x7c),fusionSource);
        }
        if(inherited)native[0x7b]|=2;
        // Native038EF03D maps core119 to CreateData+D9; getter038F4400 tests bit0.
        if(epicExchange)native[119]|=1;
        if(disjointRestricted)native[109]=1;
        if(banTransport)native[123]|=1;
        if(HasAbilities(abilities))abilities!.CopyTo(native,144);
        return native;
    }

    internal static bool HasAbilities(byte[]? abilities)
    {
        if(abilities is null||abilities.Length==0)return false;
        if(abilities.Length!=4)throw new ProtocolException("Selection requires four native lane AbilityIds");
        return abilities.AsSpan().IndexOfAnyExcept((byte)0)>=0;
    }
}
