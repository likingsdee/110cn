using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalMidsummer2021Request(int Action);
public static class LocalMidsummer2021Packets
{
    public static LocalMidsummer2021Request Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=17)throw new ProtocolException("Midsummer request must contain its opaque thirteen-byte prefix and I32 action");
        // Native callback leaves the prefix uninitialized. It grants no identity,
        // eligibility or replay authority and must never be required to be zero.
        int action=BinaryPrimitives.ReadInt32LittleEndian(body[13..]);
        if(action is not (0 or 1))throw new ProtocolException("Midsummer request action is unsupported");
        return new(action);
    }
    public static byte[] Accepted()=>[1];
    // The consumer's seven-byte shape is verified; 4/4 is this server's explicit
    // rejection policy, not a recovered official summer-reason enumeration.
    public static byte[] Rejected(ushort commonError=4,int summerReason=4)
        =>new PacketWriter(7).U8(0).U16(commonError).I32(summerReason).Bytes();
    public static byte[] Snapshot(int resultIndex,byte chance,uint claimedMask,bool completeClaimed)
    {
        if(resultIndex is < -1 or >16||resultIndex==0||chance>4||(claimedMask&~0x1FFFEu)!=0
            ||completeClaimed&&claimedMask!=0x1FFFEu)
            throw new ProtocolException("Midsummer result or account projection is invalid");
        return new PacketWriter(10).I32(resultIndex).U8(chance).I32(checked((int)claimedMask)).U8(completeClaimed?(byte)1:(byte)0).Bytes();
    }
}
