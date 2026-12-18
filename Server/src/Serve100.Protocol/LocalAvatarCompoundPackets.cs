namespace Serve100.Protocol;

public sealed record LocalAvatarCompoundRequest(ushort Source,ushort First,uint FirstTemplate,ushort Second,uint SecondTemplate,
    uint Product,ushort Ability,byte RandomStyle,byte Kind);
public sealed record LocalAvatarCompoundProduct(ushort Slot,uint Template,int RemainingSeconds,ushort Ability,byte[]? Sockets=null,byte[]? Colors=null);
public static class LocalAvatarCompoundPackets
{
    // Matched live protected client C1B772..., base140000000. Sender RVA04BB81C0..04BB8643.
    public static LocalAvatarCompoundRequest Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);var result=new LocalAvatarCompoundRequest(r.U16(),r.U16(),r.U32(),r.U16(),r.U32(),r.U32(),r.U16(),r.U8(),r.U8());r.End();
        if(result.First>479||result.Second>479||result.First==result.Second||result.RandomStyle>1)
            throw new ProtocolException("Compound avatar slots or flags are invalid");
        return result;
    }
    // Common ACK reader supplies success/error. RVA033A19F0 reads the debit list, then EXACTLY two output tuples.
    public static byte[] Accepted(LocalAvatarCompoundRequest request,IReadOnlyList<LocalAvatarCompoundProduct> products)
    {
        if(products.Count is <1 or >2||products.Any(x=>x.Slot>479||x.Template==0||x.RemainingSeconds< -1||x.Ability>=255
            ||(x.Sockets?.Length??0)>30||(x.Colors?.Length??0)>4))
            throw new ProtocolException("Compound requires one or two complete results");
        var w=new PacketWriter(131).U8(1).U8(3).U8(0).U16(request.Source).U32(1)
            .U8(1).U16(request.First).U32(1).U8(1).U16(request.Second).U32(1);
        // 033A1CBC -> 03A411C0 and 033A1CD2 -> 03A41200 both test
        // 03AC9DA0(template). A nonempty avatar ALWAYS reads two length-prefixed
        // blocks, including zero-length details. The empty second tuple reads neither.
        foreach(var p in products)w.U16(p.Slot).U32(p.Template).U32(unchecked((uint)p.RemainingSeconds)).U16(p.Ability)
            .Block(p.Sockets??[]).Block(p.Colors??[]);
        if(products.Count==1)w.U16(ushort.MaxValue).U32(0).U32(0).U16(0);
        return w.Bytes();
    }
    public static byte[] Rejected()=>[0,0,0];
}
