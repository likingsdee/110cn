namespace Serve100.Protocol;

public sealed record LocalUniqueAvatarRequest(int Mode,int Material,int First,int Second,int Target,uint Product,int Ability,int Season);
public static class LocalUniqueAvatarPackets
{
    // C1B772 F55A81..F55B93: opaque13B prefix followed by eight initialized I32 fields.
    public static LocalUniqueAvatarRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=45)throw new ProtocolException("Unique avatar requires the matched45B request");
        var r=new PacketReader(body[13..]);
        var result=new LocalUniqueAvatarRequest(unchecked((int)r.U32()),unchecked((int)r.U32()),unchecked((int)r.U32()),
            unchecked((int)r.U32()),unchecked((int)r.U32()),r.U32(),unchecked((int)r.U32()),unchecked((int)r.U32()));
        if(result.Mode is <0 or >2||result.Material is <-1 or >479||result.First is <-1 or >479||result.Second is <-1 or >479
            ||result.Target is <-1 or >479||result.Product is 0 or uint.MaxValue||result.Ability is <0 or >=255||result.Season is <1 or >100)
            throw new ProtocolException("Unique avatar fields are outside native bounds");
        return result;
    }
    // ACK1787/33B1761 -> F546DF -> 30E55B0: the final I32 is the avatar choice on success.
    // Non-avatar failure rewards retain their quantity in the same native result field.
    public static byte[] Accepted(bool upgraded,uint product,uint value)
    {
        if(upgraded?value>254:value==0)throw new ProtocolException("Invalid unique avatar result choice or reward count");
        return new PacketWriter(10).U8(1).U8(upgraded?(byte)1:(byte)0).U32(product).U32(value).Bytes();
    }
    public static byte[] Rejected()=>[0,0,0];
    // N1929/3433780 reads exactly one I32 and updates the native account energy bar.
    public static byte[] Gauge(int value)=>value is <0 or >1000?throw new ProtocolException("Invalid unique avatar gauge"):new PacketWriter(4).U32((uint)value).Bytes();
}
