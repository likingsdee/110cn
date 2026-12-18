namespace Serve100.Protocol;

public static class LocalAvatarAbilityChangePackets
{
    // AF044 03B25DC0/03B25E72..EDB. Both containers are implicit: ordinary0 and avatar1.
    public static (ushort Source,uint SourceTemplate,ushort Avatar,uint AvatarTemplate,byte Ability) Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);ushort source=r.U16();uint sourceTemplate=r.U32();ushort avatar=r.U16();
        uint avatarTemplate=r.U32();byte ability=r.U8();r.End();
        if(avatar>479||sourceTemplate is 0 or uint.MaxValue||avatarTemplate is 0 or uint.MaxValue||ability==255)
            throw new ProtocolException("Avatar ability request identity or selection is invalid");
        return(source,sourceTemplate,avatar,avatarTemplate,ability);
    }
    // AF044 038795C0 success consumer: target bag index U16, selected ability U8.
    public static byte[] Accepted(ushort avatar,byte ability)
    {
        if(avatar>479||ability==255)throw new ProtocolException("Avatar ability result is invalid");
        return new PacketWriter(4).U8(1).U16(avatar).U8(ability).Bytes();
    }
    public static byte[] Rejected()=>[0];
}
