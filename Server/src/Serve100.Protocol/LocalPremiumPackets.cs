namespace Serve100.Protocol;

public static class LocalPremiumPackets
{
    // AF044 N66 case8 at RVA033F391F: U16 subtype then U8 total capacity.
    public static byte[] CharacterSlots(byte capacity)
    {
        if(capacity is <32 or >100)throw new ProtocolException("Character capacity is outside native bounds");
        return new PacketWriter().U16(8).U8(capacity).Bytes();
    }
    // AF044 033F33C0: N66 subtype U16, type U8, remaining seconds U64.
    // Zero clears the flag; N1755 with zero does not clear it and is deliberately not used here.
    // 56 = 黑钻会员, 84 = 成长之契约（90 版 premium.CanNotifyActivation 允许 1..255 的类型走这条包）。
    public static byte[] Status(byte type,ulong remaining)
    {
        if(type is not (22 or 27 or 56 or 84 or 97 or 128 or 131)||remaining>253402300799UL)throw new ProtocolException("Unsupported premium type or remaining duration");
        return new PacketWriter().U16(2).U8(type).U64(remaining).Bytes();
    }
}
