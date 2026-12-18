using System.Collections.Immutable;
namespace Serve100.Protocol;
public sealed record LocalEmblemCompoundRow(ushort Slot,uint Template);
public static class LocalEmblemCompoundPackets
{
    public static ImmutableArray<LocalEmblemCompoundRow> Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);int count=r.U8();
        if(count is <2 or >5)throw new ProtocolException("Emblem compound requires two to five inputs");
        var rows=ImmutableArray.CreateBuilder<LocalEmblemCompoundRow>();
        for(int i=0;i<count;i++) {uint id=r.U32();ushort slot=r.U16();if(id==0||slot is <289 or >360)throw new ProtocolException("Invalid emblem compound source");rows.Add(new(slot,id));}
        r.End();return rows.ToImmutable();
    }
    // Native ACK256: common result prefix, U8 result count, (U32 template,U32 quantity).
    public static byte[] Accepted(IEnumerable<(uint Template,uint Count)> rewards)
    {
        var rows=rewards.ToArray();if(rows.Length is <1 or >32||rows.Any(r=>r.Template==0||r.Count==0))throw new ProtocolException("Invalid emblem compound rewards");
        var w=new PacketWriter().U8(1).U8((byte)rows.Length);foreach(var r in rows)w.U32(r.Template).U32(r.Count);return w.Bytes();
    }
    public static byte[] Rejected()=>[0,0,0];
}
