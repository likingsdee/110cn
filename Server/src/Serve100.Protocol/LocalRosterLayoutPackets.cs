using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalRosterLayoutRequest(byte Mode,byte Direction,byte SourceArea,uint SourceIndex,byte DestinationArea,uint DestinationIndex);
public static class LocalRosterLayoutPackets
{
    public const ushort Opcode=295;
    public static LocalRosterLayoutRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length==0||body[0]>1||body.Length!=(body[0]==0?12:11))
            throw new ProtocolException("Roster layout body length or mode is invalid");
        int at=1;byte mode=body[0],direction=mode==0?body[at++]:(byte)0;
        byte sourceArea=body[at++];uint source=BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);at+=4;
        byte destinationArea=body[at++];uint destination=BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);
        if(direction>1||sourceArea>1||destinationArea>1
            ||sourceArea==0&&source>=100||sourceArea==1&&source is 0 or >255
            ||destinationArea==0&&destination>=100||destinationArea==1&&destination is 0 or >255)
            throw new ProtocolException("Roster layout field exceeds its native bounds");
        return new(mode,direction,sourceArea,source,destinationArea,destination);
    }
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
}
