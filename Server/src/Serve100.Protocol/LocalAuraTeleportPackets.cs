namespace Serve100.Protocol;

public sealed record LocalAuraTeleportRequest(uint User,uint Npc,uint Town,byte Area,ushort X,ushort Y,byte Direction);
public static class LocalAuraTeleportPackets
{
    public const ushort Opcode=462;
    public static LocalAuraTeleportRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<18||body[18..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Aura teleport request must contain18 bytes and only zero padding");
        var r=new PacketReader(body);
        var request=new LocalAuraTeleportRequest(r.U32(),r.U32(),r.U32(),r.U8(),r.U16(),r.U16(),r.U8());
        r.Raw(r.Remaining);
        r.End();
        if(request.User!=uint.MaxValue||request.Npc!=uint.MaxValue||request.Direction!=5)
            throw new ProtocolException("Aura teleport request is not a world map destination");
        if(request.Town>byte.MaxValue||request.X>short.MaxValue||request.Y>short.MaxValue)
            throw new ProtocolException("Aura teleport destination or coordinate is invalid");
        return request;
    }
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,23,0,0,0,0,0];
}
