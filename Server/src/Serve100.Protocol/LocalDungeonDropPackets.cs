using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>A plain item or gold ground row. It carries no business owner or reward authority.</summary>
public sealed record LocalDungeonWireDrop(uint ObjectKey,ushort SceneSlot,uint ItemId,uint Amount,bool IsGold,
    uint QualitySeed=0,ushort Durability=0)
{
    public bool IsStackable {get;init;}
    public byte Binding {get;init;}
    public byte Reinforcement {get;init;}
    public byte AmplificationType {get;init;}
    public ushort AmplificationValue {get;init;}
    public int? ExpiresAt {get;init;}
    // Only a caller with matched native itemspace47/48 metadata supplies this
    // complete153B ground core. It carries no inventory UID or grant authority.
    public ImmutableArray<byte> NativeItemRaw {get;init;}
}

/// <summary>Native pickup input. Coordinates and opaque fields are reported data, not pickup qualification.</summary>
public sealed record LocalDungeonPickupRequest(uint ObjectKey,byte Field5,ushort ReportedPlayerX,ushort ReportedPlayerY,
    ushort Field10,ushort ReportedGroundX,ushort ReportedGroundY,ushort Field16,ushort Field18,
    ImmutableArray<byte> CompleteBody);

public static class LocalDungeonDropPackets
{
    // Static evidence: matched research image SHA256
    // AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E.
    // C2S1/43 sender3B35320..3B3578E writes20 bytes. Keep all opaque fields;
    // parse success does not establish run/room/object ownership or grant eligibility.
    public static LocalDungeonPickupRequest ReadPickup(ReadOnlySpan<byte> body)
    {
        if(body.Length!=20)throw new ProtocolException("Ordinary ground pickup must contain20 bytes");
        var r=new PacketReader(body);uint key=r.U32();
        if(r.U8()!=0)throw new ProtocolException("Ground pickup fixed byte must be zero");
        byte field5=r.U8();ushort x=r.U16(),y=r.U16(),field10=r.U16();
        ushort groundX=r.U16(),groundY=r.U16(),field16=r.U16(),field18=r.U16();r.End();
        return new(key,field5,x,y,field10,groundX,groundY,field16,field18,body.ToArray().ToImmutableArray());
    }

    // NOTI0/38 reader33E8E00: actor/count U16 at33E8EC7/33E8ED0, object U32
    // at33E9215, item core at33E9385, final row U16s at33E9583/33E958F.
    // The paired SceneCompat codec reads153 for native itemspaces47/48 and119
    // for ordinary rows. Conditional33E9577 U32 applies only when03AC9DA0 finds equipment
    // subtype<=11 (avatars). Creature artifacts27..29 use the existing row.
    public static byte[] DeathNotice(ushort actor,IReadOnlyList<LocalDungeonWireDrop> drops,ushort ownerActorKey)
    {
        RequireActor(actor);
        if(drops.Count>ushort.MaxValue || drops.Count>(WireRules.MaximumFrameBytes-16-8)/127)
            throw new ProtocolException("Ground drop rows exceed the native packet budget");
        if(drops.Count>0)RequireActor(ownerActorKey);
        var objectKeys=new HashSet<uint>();var slots=new HashSet<ushort>();
        int budget=8;
        foreach(var drop in drops)
        {
            Validate(drop);budget=checked(budget+(drop.NativeItemRaw.IsDefault?127:161));
            if(budget>WireRules.MaximumFrameBytes-16)throw new ProtocolException("Ground drop rows exceed the native packet budget");
        }
        var w=new PacketWriter(budget).U16(actor).U16((ushort)drops.Count);
        foreach(var drop in drops)
        {
            Validate(drop);
            if(!objectKeys.Add(drop.ObjectKey) || !slots.Add(drop.SceneSlot))
                throw new ProtocolException("Ground drop rows contain duplicate object keys or slots");
            w.U32(drop.ObjectKey);
            if(!drop.NativeItemRaw.IsDefault)w.Raw(drop.NativeItemRaw.AsSpan());
            else w.U16(drop.SceneSlot).U32(drop.ItemId)
                .U32(drop.IsGold||drop.IsStackable?drop.Amount:drop.QualitySeed).U8(drop.Reinforcement).U16(drop.Durability).U8(drop.Binding)
                .Raw(new byte[5]).U8(drop.AmplificationType).U16(drop.AmplificationValue)
                .Raw(new byte[34]).U32(checked((uint)(drop.ExpiresAt??0))).Raw(new byte[59]);
            w.U16(ushort.MaxValue).U16(ownerActorKey);
        }
        return w.Raw([0,0,255,0]).Bytes();
    }

    // NOTI0/39 reader33FE400: ordinary item branch33FEA90..33FEAC3.
    // Gold33FEF20..33FF21E requires one zero bonus plus effect value: count0
    // clears the ground pointer; count1 retains it at33FF194 for3B01AA0.
    public static byte[] PickupResult(LocalDungeonWireDrop drop,ushort picker,ushort destinationSlot,byte pickerPartySlot=0)
    {
        Validate(drop);RequireActor(picker);
        if(pickerPartySlot>=8)throw new ProtocolException("Gold pickup party slot must be in 0..7");
        if(!drop.IsGold && destinationSlot==ushort.MaxValue)
            throw new ProtocolException("Pickup destination uses the absent-slot sentinel");
        var w=new PacketWriter(drop.IsGold?55:19).U32(drop.ObjectKey).U16(picker);
        if(!drop.IsGold)return w.Raw(new byte[8]).U16(picker).U16(destinationSlot).U8(0).Bytes();
        for(int member=0;member<8;member++)
        {
            if(member==pickerPartySlot)w.U8(1).U32(drop.Amount).U8(1).U32(0).U32(0);
            else w.U8(0).U32(0);
        }
        return w.Bytes();
    }

    // CMD1/43 registered3381DEC ->337BDA0. Success returns without fields.
    // Common reader3A41FD2..3A4201E consumes result U8/error U16; failures4
    // and22 at337BDE6..337BDF6 select337C0F5 and clear ground-item pending.
    // No command-specific reader or tail exists in this failure consumer.
    public static byte[] PickupAccepted()=>[1];
    public static byte[] PickupRejected(ushort error=4)
    {
        if(error is not (4 or 21 or 22))throw new ProtocolException("Unverified ground pickup error branch");
        return new PacketWriter(3).U8(0).U16(error).Bytes();
    }

    private static void RequireActor(ushort actor)
    {if(actor is 0 or ushort.MaxValue)throw new ProtocolException("Ground notification requires a live native actor key");}
    private static void Validate(LocalDungeonWireDrop drop)
    {
        if(drop.ObjectKey==0 || drop.SceneSlot is 0 or ushort.MaxValue)
            throw new ProtocolException("Ground row requires a nonzero object and ordinary scene slot");
        bool ability=drop.AmplificationType!=0;
        if((drop.AmplificationType==0?drop.AmplificationValue!=0
                :drop.AmplificationType==0x80?drop.AmplificationValue!=0
                :drop.AmplificationType is <1 or >4||drop.AmplificationValue==0)
            ||ability&&(drop.IsGold||drop.IsStackable||drop.Reinforcement!=0))
            throw new ProtocolException("Ground amplification must be an identified result or the native unidentified sentinel");
        if(drop.Reinforcement>31||drop.Reinforcement!=0&&(drop.IsGold||drop.IsStackable))
            throw new ProtocolException("Ground reinforcement requires an ordinary equipment row");
        if(drop.Binding>1||drop.Binding!=0&&(drop.IsGold||drop.IsStackable))
            throw new ProtocolException("Ground binding requires a supported equipment acquisition state");
        if(drop.ExpiresAt is {} expiry&&(expiry<=0||drop.IsGold||!drop.IsStackable))
            throw new ProtocolException("Ground expiration requires a positive native stackable deadline");
        if(drop.IsGold)
        {
            if(drop.ItemId!=0 || drop.Amount==0 || drop.QualitySeed!=0 || drop.Durability!=0||drop.IsStackable)
                throw new ProtocolException("Gold ground row must carry only its positive amount");
        }
        else if(drop.IsStackable)
        {
            if(drop.ItemId is 0 or 1199||drop.Amount is 0 or >int.MaxValue||drop.QualitySeed!=0||drop.Durability!=0)
                throw new ProtocolException("Ordinary stackable ground row requires a positive quantity without equipment attributes");
        }
        else if(drop.ItemId is 0 or 1199 || drop.Amount!=1 || drop.QualitySeed is 0 or >999_999_998)
            throw new ProtocolException("Ordinary equipment ground row requires one item and a valid frozen quality seed");
        if(!drop.NativeItemRaw.IsDefault)
        {
            var raw=drop.NativeItemRaw.AsSpan();
            if(raw.Length!=153||drop.IsGold||BinaryPrimitives.ReadUInt16LittleEndian(raw)!=drop.SceneSlot
                ||BinaryPrimitives.ReadUInt32LittleEndian(raw[2..])!=drop.ItemId
                ||BinaryPrimitives.ReadUInt32LittleEndian(raw[6..])!=(drop.IsStackable?drop.Amount:drop.QualitySeed)
                ||raw[10]!=drop.Reinforcement||BinaryPrimitives.ReadUInt16LittleEndian(raw[11..])!=drop.Durability||raw[13]!=drop.Binding
                ||raw[19]!=drop.AmplificationType||BinaryPrimitives.ReadUInt16LittleEndian(raw[20..])!=drop.AmplificationValue
                ||BinaryPrimitives.ReadUInt32LittleEndian(raw[56..])!=checked((uint)(drop.ExpiresAt??0)))
                throw new ProtocolException("Native153 ground core differs from its explicit row facts");
        }
    }
}
