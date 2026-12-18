using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalHotkeyPackets
{
    public const ushort SaveOpcode=198, NotificationOpcode=440;
    // Native string reader accepts a positive byte length strictly below 0x578.
    public const int MaximumDataLength=1399;
    public static ImmutableArray<byte> ReadSave(ReadOnlySpan<byte> body)
    {
        if(body.Length<5 || body.Length>4+MaximumDataLength
            || BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)
            throw new ProtocolException("Invalid native hotkey snapshot length");
        return ImmutableArray.CreateRange(body[4..].ToArray());
    }
    public static byte[] Restore(ReadOnlySpan<byte> keys)
    {
        if(keys.Length is <1 or >MaximumDataLength)throw new ArgumentException("Expected native hotkey snapshot",nameof(keys));
        // Local account uses the ordinary layout (0). C198 contains only the
        // length-prefixed string; preserve its bytes without guessing key IDs.
        var body=new byte[5+keys.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),(uint)keys.Length);
        keys.CopyTo(body.AsSpan(5));return body;
    }
}
