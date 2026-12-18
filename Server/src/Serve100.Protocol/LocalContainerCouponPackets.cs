namespace Serve100.Protocol;

public static class LocalContainerCouponPackets
{
    // AF044: inventory40 -> UI166/event10 ->0398F508 sends422;
    // cargo45 ->03A02FF0 ->04098460 sends400. Both send only the source U16.
    public static ushort Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort slot=reader.U16();reader.End();
        if(slot is not (>=3 and <=8) and not (>=65 and <=120))
            throw new ProtocolException("Container coupon source must be in a consumable inventory slot");
        return slot;
    }
    // ACK400's registered consumer033C5D10 has no success tail.
    public static byte[] CargoResult(bool success)=>success?[1]:new PacketWriter(3).U8(0).U16(0).Bytes();
}
