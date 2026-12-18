namespace Serve100.Protocol;
public static class LocalEquipmentDurabilityPackets
{
    // AF044: 03AE839C/83B0 and 03AB1F67/1F7C write opcode48 + U8 actor worn slot.
    public static byte Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=1)throw new ProtocolException("Durability report must contain one actor equipment slot byte");
        return body[0];
    }
}
