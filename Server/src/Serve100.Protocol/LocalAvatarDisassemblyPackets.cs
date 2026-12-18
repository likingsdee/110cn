namespace Serve100.Protocol;
public sealed record LocalAvatarDisassemblyRequest(ushort Slot,uint Template);
public static class LocalAvatarDisassemblyPackets
{
    public static LocalAvatarDisassemblyRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Avatar disassembly requires6B");
        var r=new PacketReader(body);var result=new LocalAvatarDisassemblyRequest(r.U16(),r.U32());
        if(result.Slot>=480||result.Template is 0 or uint.MaxValue)throw new ProtocolException("Invalid avatar disassembly target");return result;
    }
    public static byte[] Accepted(ushort source,IReadOnlyList<(ushort Slot,uint Template,uint Count)> rewards)
    {
        if(source>=480||rewards.Count is 0 or >255)throw new ProtocolException("Invalid avatar disassembly result");
        var w=new PacketWriter(5+10*rewards.Count).U8(1).U16(source).U16((ushort)rewards.Count);
        foreach(var row in rewards)w.U16(row.Slot).U32(row.Template).U32(row.Count);return w.Bytes();
    }
    public static byte[] Rejected()=>[0,0,0];
}
