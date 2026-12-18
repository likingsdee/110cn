namespace Serve100.Protocol;

/// <summary>The native 195 selector preflight; this does not admit a player to a PvP channel.</summary>
public static class LocalDuelEntryPackets
{
    public const ushort ChannelInfoOpcode=195;

    // RVA033B51D0 reads result, one I32, a U8 count, then count * (I32,I32,I32).
    // Local accounts have no recorded PvP data or per-type overrides. An empty
    // snapshot lets the native selector continue without inventing ranked data.
    public static byte[] ChannelInfo()=>new PacketWriter(6).U8(1).U32(0).U8(0).Bytes();

    // Native error21 suppresses the selector while a character is not available.
    public static byte[] Unavailable()=>new PacketWriter(3).U8(0).U16(21).Bytes();
    // Native NOTI41 reads U16 room count. There are no local PvP rooms yet.
    public static byte[] EmptyRooms()=>[0,0];
    // Native NOTI124 consumes a U32 (ordinary legacy scene bytes are separate).
    public static byte[] SceneComplete()=>[0,0,0,0];
}
