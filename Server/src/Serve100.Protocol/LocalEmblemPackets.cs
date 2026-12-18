using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalEmblemRowView(ushort Slot,uint Reference,byte Socket);
public readonly record struct LocalEmblemRemainingView(ushort Slot,uint Remaining);

public static class LocalEmblemPackets
{
    private const int MaximumPadding=16;
    // 201 targets the avatar bag1 or the worn avatar list3. The U32 values are the
    // client's opaque per-instance references, not PVF template ids.
    public static (byte Space,ushort Target,uint Reference,ImmutableArray<LocalEmblemRowView> Rows) ReadAvatar(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte space=reader.U8();ushort target=reader.U16();uint reference=reader.U32();byte count=reader.U8();
        if(space is not (1 or 3)||count is <1 or >5)throw new ProtocolException("Avatar emblem request header is invalid");
        var rows=Rows(ref reader,count);
        Tail(ref reader);
        if(target>479||reference is 0 or uint.MaxValue)throw new ProtocolException("Avatar emblem target exceeds native bounds");
        return(space,target,reference,rows);
    }
    // 907: equipped-item slot U16, item reference U32, row count U8, rows(slot U16, emblem reference U32, socket U8).
    public static (ushort Target,uint Reference,ImmutableArray<LocalEmblemRowView> Rows) ReadEquipment(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort target=reader.U16();uint reference=reader.U32();byte count=reader.U8();
        if(count is <1 or >2)throw new ProtocolException("Equipment emblem request count is invalid");
        var rows=Rows(ref reader,count);
        Tail(ref reader);
        if(target>479||reference is 0 or uint.MaxValue)throw new ProtocolException("Equipment emblem target exceeds native bounds");
        return(target,reference,rows);
    }
    // 908: item slot U16, item reference U32, material slot U16.
    public static (ushort Target,uint Reference,ushort Material) ReadSocket(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort target=reader.U16();uint reference=reader.U32();ushort material=reader.U16();
        Tail(ref reader);
        if(target>479||reference is 0 or uint.MaxValue||material>360)throw new ProtocolException("Equipment socket request exceeds native bounds");
        return(target,reference,material);
    }
    // 201/907/908 success: [1][count] then the absolute remaining source amounts in slot order.
    public static byte[] Accepted(ImmutableArray<LocalEmblemRemainingView> rows)
    {
        var writer=new PacketWriter(2+rows.Length*6);writer.U8(1).U8(checked((byte)rows.Length));
        foreach(var row in rows.OrderBy(row=>row.Slot))writer.U16(row.Slot).U32(row.Remaining);
        return writer.Bytes();
    }
    // Native100 rejects these dialogs with error19, the shared "socket operation impossible" code.
    public static byte[] Rejected()=>[0,19,0];
    private static ImmutableArray<LocalEmblemRowView> Rows(ref PacketReader reader,int count)
    {
        var rows=ImmutableArray.CreateBuilder<LocalEmblemRowView>(count);
        for(int i=0;i<count;i++)rows.Add(new(reader.U16(),reader.U32(),reader.U8()));
        return rows.MoveToImmutable();
    }
    private static void Tail(ref PacketReader reader)
    {
        int remaining=reader.Remaining;
        if(remaining>MaximumPadding)throw new ProtocolException("Emblem request has excess tail bytes");
        var tail=reader.Raw(remaining);
        foreach(byte value in tail)if(value!=0)throw new ProtocolException("Emblem request has non-zero padding");
    }
}
