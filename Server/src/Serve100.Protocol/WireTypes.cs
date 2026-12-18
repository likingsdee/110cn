namespace Serve100.Protocol;

public enum TransportKind { Channel, Game }
public enum PacketDirection { ClientToServer, ServerToClient }
public sealed class ProtocolException(string message) : Exception(message);
public readonly record struct RouteKey(TransportKind Transport, PacketDirection Direction, byte Class, ushort Opcode);
public sealed record WirePacket(TransportKind Transport, PacketDirection Direction, byte Class,
    ushort Opcode, ushort Sequence, bool Compressed, byte[] Body, byte[] Raw)
{
    public RouteKey Key => new(Transport, Direction, Class, Opcode);
}

public static class WireRules
{
    public const int MaximumFrameBytes = 1024 * 1024;
    public const int ChannelMaximumRequestBytes = 4096;
    public static int HeaderSize(TransportKind kind, PacketDirection direction) => kind == TransportKind.Channel
        ? 11 : direction == PacketDirection.ClientToServer ? 13 : 16;
    public static int LengthOffset(TransportKind kind) => kind == TransportKind.Channel ? 2 : 3;
    public static int ValidateDeclaredLength(ReadOnlySpan<byte> header, TransportKind kind,
        PacketDirection direction, int maximum)
    {
        int min = HeaderSize(kind, direction);
        if (header.Length < min) throw new ProtocolException("Truncated header");
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[LengthOffset(kind)..]);
        int limit = kind == TransportKind.Channel && direction == PacketDirection.ClientToServer
            ? Math.Min(maximum, ChannelMaximumRequestBytes) : maximum;
        if (length < min || length > limit) throw new ProtocolException($"Invalid declared length {length}; range {min}..{limit}");
        return length;
    }
}
