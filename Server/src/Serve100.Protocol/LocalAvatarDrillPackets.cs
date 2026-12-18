namespace Serve100.Protocol;

public static class LocalAvatarDrillPackets
{
    // 04A732E0: U16 avatar bag index, U32 avatar template, U16 ordinary source index.
    public static (ushort Avatar,uint Template,ushort Source) Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);ushort avatar=r.U16();uint template=r.U32();ushort source=r.U16();r.End();
        if(avatar>479||template is 0 or uint.MaxValue||source>120)throw new ProtocolException("Avatar drill request exceeds native inventory bounds");
        return(avatar,template,source);
    }
    // ACK206 at033997E0 reads avatar U16 and ordinary source U16 after common success.
    public static byte[] Accepted(ushort avatar,ushort source)=>new PacketWriter(5).U8(1).U16(avatar).U16(source).Bytes();
    public static byte[] Rejected()=>[0,0,0];
}
