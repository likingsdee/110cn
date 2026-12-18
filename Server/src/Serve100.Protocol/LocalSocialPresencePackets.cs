namespace Serve100.Protocol;

/// <summary>Matched100 NOTI6: registration RVA03436172, consumer034344C0 reads one U16 through05079800.</summary>
public static class LocalSocialPresencePackets
{
    public static byte[] Remove(ushort character) => new PacketWriter(2).U16(character).Bytes();
}
