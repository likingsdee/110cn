using System.Buffers.Binary;

namespace Serve100.Protocol;

// Actor33EDC30 has a conditional grammar. Raw119 supplies frozen fields, never a truncated actor row.
public sealed record LocalEquipmentView(byte Slot,uint TemplateId,uint QualitySeed,ushort Durability,byte[] Raw119)
{
    public byte Reinforcement { get; init; }
    public byte Forge { get; init; }
    public byte AmplificationType { get; init; }
    public ushort AmplificationValue { get; init; }
    public uint LinkedTemplateId { get; init; }
    public byte[] LinkedRaw { get; init; } = [];
    public byte[] AvatarSockets { get; init; } = [];
    public byte[] AvatarColors { get; init; } = [];
    public int AvatarLifetimeSeconds { get; init; }
    public byte[]? SelectionAbilities {get;init;}
    public uint FusionSource {get;init;} public bool Inherited {get;init;}
    public Client110ItemExtensionView? Client110Extension { get; init; }
}

public static class LocalEquipmentPackets
{
    public static void Validate(LocalEquipmentView row)=>Validate(row,false);
    internal static void Validate(LocalEquipmentView row,bool creature)
    {
        if(row.TemplateId is 0 or uint.MaxValue || (row.QualitySeed==0 || !creature && row.QualitySeed>=999999999)
            || (creature?row.Slot is not (26 or 33):row.Slot is >36 or 26 or 30 or 31 or 33) || row.Raw119 is not {Length:119}
            || row.LinkedTemplateId==uint.MaxValue || row.LinkedRaw is null || row.LinkedRaw.Length>30
            || row.AvatarSockets is null || row.AvatarSockets.Length>30 || row.AvatarColors is null || row.AvatarColors.Length>4
            || row.Slot>11 && (row.AvatarSockets.Length!=0 || row.AvatarColors.Length!=0)
            || (row.LinkedTemplateId==0 || row.Slot!=9) && row.LinkedRaw.Length!=0
            || row.Raw119[0x27]>2 || row.Raw119[0x3c]>2 || row.Raw119[0x47]>3)
            throw new ProtocolException("Invalid native equipment identity, slot or bounded conditional fields");
        if(row.FusionSource>int.MaxValue||(row.FusionSource!=0||row.Inherited||LocalEquipmentSelectionPackets.HasAbilities(row.SelectionAbilities))&&(creature||row.Slot<=11))
            throw new ProtocolException("Selection AbilityIds require ordinary equipment");
    }
    public static byte[] Summary(LocalEquipmentView row)
    {
        Validate(row);
        var w=new PacketWriter(64).U8(row.Slot).U32(row.TemplateId).Block(row.AvatarColors)
            .U8(row.Slot==12?unchecked((byte)(row.Reinforcement<<1)):(byte)0)
            .U32(row.LinkedTemplateId);
        if(row.LinkedTemplateId>0 && row.Slot==9)w.Block(row.LinkedRaw);return w.U32(0).U8(0).Bytes();
    }
    public static byte[] ActorRow(LocalEquipmentView row)
    {
        Validate(row);return ActorRowBody(row,null);
    }
    // 033EDEBF -> CreateData+28 -> object+1308: type26 adds signed remaining seconds.
    public static byte[] ActorCreature(LocalCreatureView pet,byte slot=26)
    {
        _=LocalSpecialAssetsPackets.Creatures([pet]);
        byte[] raw=pet.Core119??new byte[119];
        var row=new LocalEquipmentView(slot,pet.TemplateId,pet.NativeSerial,0,raw);
        if(pet.RemainingSeconds< -1)throw new ProtocolException("Invalid creature remaining lifetime");
        Validate(row,true);return ActorRowBody(row,unchecked((uint)pet.RemainingSeconds));
    }
    private static byte[] ActorRowBody(LocalEquipmentView row,uint? creatureRemainingSeconds)
    {
        byte[] raw=row.Raw119;
        uint U32(int at)=>BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at,4));
        ushort U16(int at)=>BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at,2));
        // Slot9 with every avatar field uses 208 bytes including the fusion fields and explicit four-byte selection block.
        var w=new PacketWriter(208).U8(row.Slot).U32(row.TemplateId).U32(row.Slot<=11?unchecked((uint)row.AvatarLifetimeSeconds):row.QualitySeed)
            .U8(row.Reinforcement).U16(row.Durability).U32(row.LinkedTemplateId);
        if(row.LinkedTemplateId>0 && row.Slot==9)w.Block(row.LinkedRaw);
        w.U32(U32(14)).U8(raw[18]).U8(row.AmplificationType).U16(row.AmplificationValue);
        if(creatureRemainingSeconds is {} seconds)w.U32(seconds);
        if(row.Slot<=11)w.Block(row.AvatarSockets).Block(row.AvatarColors);
        w.U8(raw[0x27]);
        for(int i=0;i<raw[0x27];i++)w.U32(U32(0x28+i*4)).U8(raw[0x30+i]).U8(raw[0x32+i]).U8(raw[0x34+i]).U8(raw[0x36+i]);
        w.U32(U32(0x38)).U8(raw[0x3c]).Raw(raw.AsSpan(0x3d,raw[0x3c]*4)).U16(U16(0x45)).U8(raw[0x47]);
        for(int i=0;i<raw[0x47];i++)w.U8(raw[0x48+i]).U8(raw[0x4b+i]).U8(raw[0x4e+i]);
        if(raw[0x47]>0){w.U8(raw[0x51]).U8(raw[0x52]);if(raw[0x52]!=255)w.U8(raw[0x53]).Raw(raw.AsSpan(0x54,3));}
        w.U8(row.Forge).U8(raw[0x58]).U8(raw[0x59]).U16(U16(0x5a)).Raw(raw.AsSpan(0x5c,5));
        Late(0x61,4);Late(0x65,8);w.U8(raw[0x6d]);Late(0x72,5);
        // Original 033EE1D7 / 1EB short blocks and 1F8 source ID.
        w.Block(ReadOnlySpan<byte>.Empty);
        byte flags=(byte)((row.FusionSource!=0?4:0)|(row.Inherited?2:0));
        w.Block(flags==0?ReadOnlySpan<byte>.Empty:[flags]);
        w.U32(row.FusionSource);
        // Native033EE201 reuses its four-byte destination between rows. A zero
        // length leaves the previous row's IDs intact, so always send all four.
        if(LocalEquipmentSelectionPackets.HasAbilities(row.SelectionAbilities))w.Block(row.SelectionAbilities);
        else w.U32(4).U32(0);
        return w.Bytes();
        void Late(int at,int width)
        {var data=raw.AsSpan(at,width);w.Block(data.IndexOfAnyExcept((byte)0)>=0?data:ReadOnlySpan<byte>.Empty);}
    }
}
