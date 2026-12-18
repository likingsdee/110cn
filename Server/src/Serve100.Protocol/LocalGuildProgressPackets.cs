namespace Serve100.Protocol;

public sealed record LocalGuildProgressRequest(ushort Opcode,uint ContentId=0,int DonationGold=0);
public sealed record LocalGuildDungeonRow(uint DungeonIndex,uint ClearCount);
// N731's three fixed U32 values are kept distinct until their business meaning
// is selected by the matching guild-dungeon resource and state owner.
public sealed record LocalGuildDungeonView(bool Active,uint State44,uint State48,uint State4C,
    IReadOnlyList<LocalGuildDungeonRow> Rows);

public static class LocalGuildProgressPackets
{
    public static LocalGuildProgressRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);uint content=0;int donation=0;
        switch(opcode)
        {
            case 73:case 265:break;
            // Explicit legacy86 compatibility grammar. A matching100 UI
            // producer has not yet been established for this retained command.
            case 346:donation=r.I32();break;
            case 753:content=r.U32();break;
            default:throw new ProtocolException("Unsupported native guild progress command");
        }
        r.End();return new(opcode,content,donation);
    }
    // ACK753's first success-tail byte is read but not used by 0339CAD0.
    // The following U32 is the content ID used for the resource lookup.
    public static byte[] ContentPurchased(uint contentId)=>new PacketWriter(6).U8(1).U8(0).U32(contentId).Bytes();
    public static byte[] DungeonInfo(LocalGuildDungeonView view)
    {
        if(view.Rows.Count>1000||view.Rows.Any(r=>r.DungeonIndex==0)
            ||view.Rows.Select(r=>r.DungeonIndex).Distinct().Count()!=view.Rows.Count)
            throw new ProtocolException("Invalid complete native guild dungeon projection");
        var w=new PacketWriter().U8(view.Active?(byte)1:(byte)0).U32(view.State44).U32(view.State48).U32(view.State4C).U32((uint)view.Rows.Count);
        foreach(var row in view.Rows)w.U32(row.DungeonIndex).U32(row.ClearCount);
        return w.Bytes();
    }
    public static byte[] DungeonRepeatProgress(uint progress)=>new PacketWriter(4).U32(progress).Bytes();
}
