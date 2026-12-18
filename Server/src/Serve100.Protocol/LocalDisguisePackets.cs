namespace Serve100.Protocol;

public sealed record LocalDisguiseRequest(byte Kind,uint Form,uint Source);
public static class LocalDisguisePackets
{
    public static LocalDisguiseRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=9)throw new ProtocolException("Native disguise211 requires U8/U32/U32");
        var reader=new PacketReader(body);var value=new LocalDisguiseRequest(reader.U8(),reader.U32(),reader.U32());reader.End();
        if(value.Kind is <1 or >3||value.Form is 0 or >int.MaxValue||value.Source is 0 or >int.MaxValue)
            throw new ProtocolException("Native disguise request identifiers are outside their signed range");
        return value;
    }
    public static void ReadCancel(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Native disguise212 cancel has no payload");}
}
