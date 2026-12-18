namespace Serve100.Protocol;

public static class LocalAvatarDyePackets
{
    // AF044 03883060: ordinary dye bag index then avatar bag index, U16 each.
    public static (ushort Source,ushort Avatar) Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);ushort source=r.U16(),avatar=r.U16();r.End();
        if(avatar>479)throw new ProtocolException("Dye inventory index is invalid");
        return(source,avatar);
    }
    // Registered at00031260, success reader03880F80 reads U16 + native Raw4.
    public static byte[] Accepted(ushort avatar,ReadOnlySpan<byte> colors)
    {
        if(avatar>479||colors.Length!=4)throw new ProtocolException("Dye result must contain one complete avatar color detail");
        return new PacketWriter(11).U8(1).U16(avatar).Block(colors).Bytes();
    }
    public static byte[] Rejected()=>[0];
}
