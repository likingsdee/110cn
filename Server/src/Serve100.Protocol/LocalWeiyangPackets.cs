using System.Collections.Immutable;
using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalWeiyangDungeonInfo(ImmutableArray<byte> BuffIds,byte NormalMonsterCount,byte FollowerMonsterCount,int Floor,int FusionPower);
public readonly record struct LocalWeiyangItemReference(int Slot,uint TemplateId);
public sealed record LocalWeiyangItemRow(ImmutableArray<byte> Raw);
public abstract record LocalWeiyangRequest
{
    public required ImmutableArray<byte> NativePrefix {get;init;}
    public required ImmutableArray<byte> Body {get;init;}
}
public sealed record LocalWeiyangDungeonRequest(sbyte Operation,int CompassSlot):LocalWeiyangRequest;
public sealed record LocalWeiyangOddCompoundRequest(byte Mode,LocalWeiyangItemReference First,LocalWeiyangItemReference Second,int MaterialSlot):LocalWeiyangRequest;
public sealed record LocalWeiyangOddSealRequest(LocalWeiyangItemReference Source,int MaterialSlot):LocalWeiyangRequest;
public sealed record LocalWeiyangCompassCompoundRequest(ImmutableArray<LocalWeiyangItemReference> Sources):LocalWeiyangRequest;
public sealed record LocalWeiyangCompassFusionRequest(LocalWeiyangItemReference Source,int MaterialSlot):LocalWeiyangRequest;

public static class LocalWeiyangPackets
{
    public const ushort DungeonCommand=1782,OddCompoundCommand=1783,OddSealCommand=1784,
        CompassCompoundCommand=1822,CompassFusionCommand=1823,DungeonInfoNotification=1926,EnterableCompassNotification=1927;
    // These are decoded application bodies. Native make-command writes a separate13B frame header.
    // The leading13B in these structs are retained verbatim, without assigning identity or permission semantics.
    public static LocalWeiyangDungeonRequest ReadDungeon(ReadOnlySpan<byte> body)
    {
        RequireLength(body,18);var proof=Proof(body);var r=new PacketReader(body[13..]);
        return new(unchecked((sbyte)r.U8()),r.I32()){NativePrefix=proof.Prefix,Body=proof.Body};
    }
    public static LocalWeiyangOddCompoundRequest ReadOddCompound(ReadOnlySpan<byte> body)
    {
        RequireLength(body,34);var proof=Proof(body);var r=new PacketReader(body[13..]);
        return new(r.U8(),Reference(ref r),Reference(ref r),r.I32()){NativePrefix=proof.Prefix,Body=proof.Body};
    }
    public static LocalWeiyangOddSealRequest ReadOddSeal(ReadOnlySpan<byte> body)
    {
        RequireLength(body,25);var proof=Proof(body);var r=new PacketReader(body[13..]);
        return new(Reference(ref r),r.I32()){NativePrefix=proof.Prefix,Body=proof.Body};
    }
    public static LocalWeiyangCompassCompoundRequest ReadCompassCompound(ReadOnlySpan<byte> body)
    {
        RequireLength(body,45);var proof=Proof(body);var r=new PacketReader(body[13..]);
        return new([Reference(ref r),Reference(ref r),Reference(ref r),Reference(ref r)]){NativePrefix=proof.Prefix,Body=proof.Body};
    }
    public static LocalWeiyangCompassFusionRequest ReadCompassFusion(ReadOnlySpan<byte> body)
    {
        RequireLength(body,25);var proof=Proof(body);var r=new PacketReader(body[13..]);
        return new(Reference(ref r),r.I32()){NativePrefix=proof.Prefix,Body=proof.Body};
    }
    private static LocalWeiyangItemReference Reference(ref PacketReader reader)=>new(reader.I32(),reader.U32());
    private static void RequireLength(ReadOnlySpan<byte> body,int length)
    {if(body.Length!=length)throw new ProtocolException($"Weiyang request requires the matched{length}B application body");}
    private static (ImmutableArray<byte> Prefix,ImmutableArray<byte> Body) Proof(ReadOnlySpan<byte> body)=>
        (ImmutableArray.Create(body[..13].ToArray()),ImmutableArray.Create(body.ToArray()));
    // 00398D70 initializes raw119..152 to zero. Only these eight bytes have Odd type/value semantics.
    // This projection creates a fresh native row; an existing instance must retain its complete raw153.
    public static byte[] FreshOddRaw(ReadOnlySpan<byte> raw119,ReadOnlySpan<byte> types,ReadOnlySpan<byte> values)
    {
        if(raw119.Length!=119||types.Length!=4||values.Length!=4)
            throw new ProtocolException("Fresh Odd projection requires119B core and four type/value bytes");
        var template=BinaryPrimitives.ReadUInt32LittleEndian(raw119[2..]);
        if(template is 0 or uint.MaxValue)throw new ProtocolException("Fresh Odd projection requires a non-sentinel template");
        var full=new byte[153];raw119.CopyTo(full);types.CopyTo(full.AsSpan(128));values.CopyTo(full.AsSpan(132));return full;
    }
    // CommonStackable's16B instance block: eight buff IDs, then native U8/U8/U16/U32 fields.
    // Unknown fields retain neutral names and their exact bytes; they are not recomputed here.
    public static byte[] FreshCompassRaw(ReadOnlySpan<byte> raw119,ReadOnlySpan<byte> buffs,byte native8,byte normalMonsterCount,ushort native10,uint native12,int completedTrades=0)
    {
        if(raw119.Length!=119||buffs.Length!=8)throw new ProtocolException("Compass projection requires119B core and eight buff IDs");
        var template=BinaryPrimitives.ReadUInt32LittleEndian(raw119[2..]);
        if(template is 0 or uint.MaxValue)throw new ProtocolException("Compass projection requires a non-sentinel template");
        var full=new byte[153];raw119.CopyTo(full);buffs.CopyTo(full.AsSpan(128));
        if(completedTrades is <0 or >1)throw new ProtocolException("Compass completed trade count is outside its native policy");
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(120),completedTrades);
        full[136]=native8;full[137]=normalMonsterCount;
        BinaryPrimitives.WriteUInt16LittleEndian(full.AsSpan(138),native10);
        BinaryPrimitives.WriteUInt32LittleEndian(full.AsSpan(140),native12);return full;
    }
    // N13 special lists47/48 and N14 use listU8/countU16, without the common inventory capacity.
    // Complete native rows are preserved verbatim. They are wire DTOs, not proof of a complete owned asset.
    public static byte[] ItemRows(byte inventory,IReadOnlyList<LocalWeiyangItemRow> rows)
    {
        if(inventory is not (47 or 48)||rows.Count>ushort.MaxValue)
            throw new ProtocolException("Invalid Weiyang inventory or native row count");
        var writer=new PacketWriter().U8(inventory).U16((ushort)rows.Count);
        foreach(var row in rows)
        {
            var raw=row.Raw.AsSpan();
            if(raw.Length!=153)throw new ProtocolException("Weiyang item rows require the complete153B core");
            var template=BinaryPrimitives.ReadUInt32LittleEndian(raw[2..]);
            if(template==0)
                throw new ProtocolException("Weiyang row needs a template or clear sentinel");
            writer.Raw(raw);
        }
        return writer.Bytes();
    }
    // B744DE/B744E5 bind N1927. Requires the paired conditional119/153 launcher codec.
    public static byte[] EnterableCompass(ReadOnlySpan<byte> raw153)
    {
        if(raw153.Length!=153)throw new ProtocolException("Weiyang compass preview requires the native153B item raw");
        var template=BinaryPrimitives.ReadUInt32LittleEndian(raw153[2..]);
        if(template is 0 or uint.MaxValue)throw new ProtocolException("Weiyang compass preview requires a non-sentinel template");
        return new PacketWriter(154).U8(0).Raw(raw153).Bytes();
    }
    public static byte[] EnterableCompassCleared()=>[1];
    // C1B772 B79C67 reads18B before B7C5A0 consumes eight U8 buffs and two U8 counts.
    public static byte[] DungeonInfo(LocalWeiyangDungeonInfo info)
    {
        if(info.BuffIds.IsDefault||info.BuffIds.Length!=8)throw new ProtocolException("Weiyang dungeon info requires eight buff IDs");
        return new PacketWriter(18).Raw(info.BuffIds.AsSpan()).U8(info.NormalMonsterCount).U8(info.FollowerMonsterCount)
            .I32(info.Floor).I32(info.FusionPower).Bytes();
    }
    // The common accepted flag gates the fixed business block; businessError does not shorten it.
    // B79326 reads9B, then B7932B sign-extends operation and B7933F checks businessError.
    public static byte[] DungeonAcknowledged(int businessError,sbyte operation,int result)=>
        new PacketWriter(10).U8(1).I32(businessError).U8(unchecked((byte)operation)).I32(result).Bytes();
    // B796D8/B79888/B78E37/B79146 read8B, then branch on its first I32.
    public static byte[] OddCompoundAcknowledged(int businessError,int resultKey)=>ItemAcknowledged(businessError,resultKey);
    public static byte[] OddSealAcknowledged(int businessError,int resultKey)=>ItemAcknowledged(businessError,resultKey);
    public static byte[] CompassCompoundAcknowledged(int businessError,int resultKey)=>ItemAcknowledged(businessError,resultKey);
    public static byte[] CompassFusionAcknowledged(int businessError,int resultKey)=>ItemAcknowledged(businessError,resultKey);
    private static byte[] ItemAcknowledged(int businessError,int resultKey)=>new PacketWriter(9).U8(1).I32(businessError).I32(resultKey).Bytes();
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
