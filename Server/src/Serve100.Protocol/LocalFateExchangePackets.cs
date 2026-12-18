using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public enum LocalFateExchangeCountsRequestShape { Native4,Reference8 }
public sealed record LocalFateExchangeCountsRequest(uint Npc,LocalFateExchangeCountsRequestShape Shape,
    ImmutableArray<byte> CompleteBody);

public static class LocalFateExchangePackets
{
    public const int MaximumAccountProducts=7;
    public const int MaximumNpcProducts=4096;

    // The same native callback reads character-new, legacy, account-new, legacy.
    // New and old PVF purchase-limit tags both populate the new-rule vectors.
    public static byte[] NpcCounts707(IReadOnlyList<(byte Group,uint Product,int Purchased)> counts)
    {
        if(counts is null||counts.Count>MaximumNpcProducts||counts.Any(r=>r.Group>3||r.Product is 0 or >int.MaxValue||r.Purchased<0)
            ||counts.Select(r=>(r.Group,r.Product)).Distinct().Count()!=counts.Count)
            throw new ProtocolException("NPC purchase-count projection has invalid or duplicate rows");
        var writer=new PacketWriter(17+8*counts.Count).U8(1);
        for(byte group=0;group<4;group++)
        {
            var rows=counts.Where(r=>r.Group==group).OrderBy(r=>r.Product).ToArray();writer.I32(rows.Length);
            foreach(var row in rows)writer.I32((int)row.Product).I32(row.Purchased);
        }
        return writer.Bytes();
    }

    // AF044 sender2FBA540 writes exactly one U32. The matching reference's
    // eight-byte body is a separate compatibility form, never native padding.
    public static LocalFateExchangeCountsRequest ReadCounts707(ReadOnlySpan<byte> body)=>body.Length switch
    {
        4=>ReadNativeCounts707(body),
        8=>ReadReferenceCounts707(body),
        _=>throw new ProtocolException("Purchase-count query requires native4 or reference8 bytes")
    };
    public static LocalFateExchangeCountsRequest ReadNativeCounts707(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Native purchase-count query requires4 bytes");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body),LocalFateExchangeCountsRequestShape.Native4,
            body.ToArray().ToImmutableArray());
    }
    public static LocalFateExchangeCountsRequest ReadReferenceCounts707(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8 || BinaryPrimitives.ReadUInt32LittleEndian(body[4..])!=0)
            throw new ProtocolException("Reference purchase-count query requires8 bytes and a zero U32 tail");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body),LocalFateExchangeCountsRequestShape.Reference8,
            body.ToArray().ToImmutableArray());
    }

    // Class1/op707 callback33C3CF0 consumes four signed-I32 count groups.
    // Only account-new is projected here; product IDs are emitted in ascending
    // order. Nonnegative signed counts preserve the reader's actual width;
    // the Game owner separately enforces this activity's purchase limit0/1.
    public static byte[] Counts707(IReadOnlyList<(uint Product,int Purchased)> account)
    {
        if(account is null || account.Count>MaximumAccountProducts)
            throw new ProtocolException("Account purchase-count projection exceeds the supported product bound");
        var rows=account.ToArray();
        if(rows.Any(row=>row.Product is 0 or >int.MaxValue || row.Purchased<0)
            || rows.Select(row=>row.Product).Distinct().Count()!=rows.Length)
            throw new ProtocolException("Account purchase-count projection has invalid or duplicate rows");
        var writer=new PacketWriter(17+8*rows.Length).U8(1).I32(0).I32(0).I32(rows.Length);
        foreach(var row in rows.OrderBy(row=>row.Product))writer.I32(checked((int)row.Product)).I32(row.Purchased);
        return writer.I32(0).Bytes();
    }

    // Common class1 reader3A41FDD/3A4201E consumes U8 flag and U16 error
    // before registry dispatch3A40930->3A43430. Callback failure reads no tail.
    // Error0 preserves an uninterpreted public envelope, not a UI error label.
    public static byte[] Failure707(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
