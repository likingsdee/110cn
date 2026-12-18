namespace Serve100.Protocol;

public sealed record LocalGuildCargoRequest(ushort Opcode,byte List=0,ushort SourceSlot=0,uint TemplateId=0,uint Count=0,
    ushort DestinationSlot=0,uint DestinationTemplateId=0);
public static class LocalGuildCargoPackets
{
    public static LocalGuildCargoRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);LocalGuildCargoRequest request;
        switch(opcode)
        {
            case 261:request=new(opcode);break;
            case 247:request=new(opcode,r.U8(),r.U16(),r.U32(),r.U32(),r.U16());break;
            case 248:
                ushort slot=r.U16();uint template=r.U32(),count=r.U32();
                request=new(opcode,r.U8(),slot,template,count);break;
            case 249:
                ushort source=r.U16();uint item=r.U32();ushort destination=r.U16();uint target=r.U32();
                request=new(opcode,0,source,item,0,destination,target);break;
            default:throw new ProtocolException("Unsupported native guild cargo command");
        }
        r.End();return request;
    }
    public static byte[] Rejected(ushort error=0)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] Snapshot(ushort capacity,IReadOnlyList<LocalBagItemView> items,bool accepted=false,bool client110=false)
    {
        if(capacity==0||capacity>short.MaxValue||items.Count>capacity||items.Any(i=>i.Slot>=capacity)
            ||items.Select(i=>i.Slot).Distinct().Count()!=items.Count)throw new ProtocolException("Invalid complete guild cargo projection");
        var w=new PacketWriter();if(accepted)w.U8(1);w.U32(capacity).U16(checked((ushort)items.Count));
        // 100-cap consumes 153B cores; 110CN ACK261 (0x3f8544f) & N237 (0x4005f94) consume 188B (0xBC) cores.
        foreach(var row in items.OrderBy(i=>i.Slot))
            w.Raw(client110?Client110AssetsPackets.ItemRow(row):LocalAssetsPackets.ItemRow(row));
        return w.Bytes();
    }
    public static byte[] PushAccepted(LocalGuildCargoRequest request)=>new PacketWriter(10).U8(1).U8(request.List)
        .U16(request.SourceSlot).U32(request.Count).U16(request.DestinationSlot).Bytes();
    public static byte[] PopAccepted(LocalGuildCargoRequest request,ushort destination)=>new PacketWriter(10).U8(1)
        .U16(request.SourceSlot).U8(request.List).U16(destination).U32(request.Count).Bytes();
    public static byte[] MoveAccepted(LocalGuildCargoRequest request)=>new PacketWriter(5).U8(1)
        .U16(request.SourceSlot).U16(request.DestinationSlot).Bytes();
}
