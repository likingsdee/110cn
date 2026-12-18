namespace Serve100.Protocol;

public readonly record struct LocalEmblemUpgradeRequest(int TargetSlot,int Socket,int MaterialSlot,int TicketSlot);
public static class LocalEmblemUpgradePackets
{
    public const ushort Opcode=1788;
    public const int LogicalLength=29;
    public static LocalEmblemUpgradeRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (LogicalLength or 32)||body[LogicalLength..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Emblem upgrade request must contain29 bytes and only zero padding");
        var reader=new PacketReader(body);
        reader.Raw(13);
        int target=reader.I32(),socket=reader.I32(),material=reader.I32(),ticket=reader.I32();
        reader.Raw(body.Length-LogicalLength);
        reader.End();
        if(target is <0 or >short.MaxValue||material is <0 or >short.MaxValue||ticket is <0 or >short.MaxValue||socket is <0 or >1)
            throw new ProtocolException("Emblem upgrade slot or socket is outside its native range");
        return new(target,socket,material,ticket);
    }
    public static byte[] Accepted(short targetSlot)=>[1,0,0,0,0,(byte)targetSlot,(byte)(targetSlot>>8),(byte)(targetSlot>>16),(byte)(targetSlot>>24)];
    public static byte[] Rejected()=>[0,4,0];
}
