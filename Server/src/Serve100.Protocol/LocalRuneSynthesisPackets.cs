using System.Collections.Immutable;
namespace Serve100.Protocol;

public sealed record LocalRuneSynthesisRequest(byte Group,byte Mode,uint Count,uint Rarity,
    ImmutableArray<ushort> Slots,uint TicketTemplate,ushort TicketSlot);
public static class LocalRuneSynthesisPackets
{
    public const ushort Opcode=1650;
    public static LocalRuneSynthesisRequest Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);r.Raw(13);
        byte group=r.U8(),mode=r.U8();uint count=r.U32(),rarity=r.U32();
        var slots=ImmutableArray.Create(r.U16(),r.U16(),r.U16(),r.U16(),r.U16());
        var result=new LocalRuneSynthesisRequest(group,mode,count,rarity,slots,r.U32(),r.U16());r.End();return result;
    }
    // 00F13C80 consumes these fields before constructing the result-window row.
    public static byte[] Accepted(ushort slot,uint template,bool upgraded)
        =>new PacketWriter(8).U8(1).U16(slot).U32(template).U8(upgraded?(byte)1:(byte)0).Bytes();
    public static byte[] Rejected()=>[0,0,0];
}
