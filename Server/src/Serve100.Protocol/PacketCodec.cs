using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class PacketCodec
{
    private static readonly uint[] Table = BuildTable();
    private static uint[] BuildTable()
    {
        var t = new uint[256]; uint v = 1;
        for (int bit = 128; bit != 0; bit >>= 1)
        {
            v = (v & 1) != 0 ? 0x4DB89129 ^ (v >> 1) : v >> 1;
            for (int i = 0; i < 256; i += bit << 1)
                for (int j = 0; j < bit; j++) t[i + bit + j] = t[i + j] ^ v;
        }
        return t;
    }
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint value = uint.MaxValue;
        foreach (byte b in data) value = Table[(value ^ b) & 255] ^ (value >> 8);
        return ~value;
    }
    public static void Validate(ReadOnlySpan<byte> raw, TransportKind kind, PacketDirection direction,
        int maximum = WireRules.MaximumFrameBytes)
        => ValidateAndReadCompressionMarker(raw, kind, direction, maximum);
    private static bool ValidateAndReadCompressionMarker(ReadOnlySpan<byte> raw, TransportKind kind,
        PacketDirection direction, int maximum)
    {
        int length = WireRules.ValidateDeclaredLength(raw, kind, direction, maximum);
        if (length != raw.Length) throw new ProtocolException("Frame length differs from header");
        if (kind == TransportKind.Channel)
        {
            byte prefix = direction == PacketDirection.ClientToServer ? (byte)0 : (byte)0x7C;
            if (raw[0] != prefix || BinaryPrimitives.ReadUInt32LittleEndian(raw[6..]) != 0 || raw[10] != 1)
                throw new ProtocolException("Invalid local channel header");
            return false;
        }
        bool marker = direction == PacketDirection.ServerToClient && raw[15] == 1;
        if (marker)
        {
            if (raw[0] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(raw[7..]) != 1
                || BinaryPrimitives.ReadUInt32LittleEndian(raw[11..]) != 0)
                throw new ProtocolException("Invalid marker16 header");
        }
        else if (Checksum(raw[11..]) != BinaryPrimitives.ReadUInt32LittleEndian(raw[7..]))
            throw new ProtocolException("CRC mismatch");
        return marker;
    }
    public static WirePacket Decode(ReadOnlySpan<byte> raw, TransportKind kind, PacketDirection direction,
        int maximum = WireRules.MaximumFrameBytes)
    {
        bool marker = ValidateAndReadCompressionMarker(raw, kind, direction, maximum);
        int header = WireRules.HeaderSize(kind, direction);
        if (kind == TransportKind.Channel)
            return new(kind, direction, raw[0], raw[1], 0, false, raw[header..].ToArray(), raw.ToArray());
        // Body stays in its exact on-wire form. Expansion is explicit and bounded.
        return new(kind, direction, raw[0], BinaryPrimitives.ReadUInt16LittleEndian(raw[1..]),
            BinaryPrimitives.ReadUInt16LittleEndian(raw[11..]), marker, raw[header..].ToArray(), raw.ToArray());
    }
    public static byte[] EncodeGame(PacketDirection direction, byte @class, ushort opcode, ushort sequence,
        ReadOnlySpan<byte> body, bool compressed = false)
    {
        int header = WireRules.HeaderSize(TransportKind.Game, direction);
        if (body.Length > WireRules.MaximumFrameBytes - header) throw new ProtocolException("Outgoing frame too large");
        if (compressed && (direction != PacketDirection.ServerToClient || @class != 0))
            throw new ProtocolException("marker16 requires S2C class0");
        byte[] raw = new byte[header + body.Length]; raw[0] = @class;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), raw.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), sequence);
        body.CopyTo(raw.AsSpan(header));
        if (compressed) { raw.AsSpan(11, 5).Clear(); raw[15] = 1; BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), 1); }
        else BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), Checksum(raw.AsSpan(11)));
        return raw;
    }
    public static byte[] EncodeChannel(PacketDirection direction, byte opcode, ReadOnlySpan<byte> body)
    {
        int limit = direction == PacketDirection.ClientToServer ? WireRules.ChannelMaximumRequestBytes : WireRules.MaximumFrameBytes;
        if (body.Length > limit - 11) throw new ProtocolException("Channel body too large");
        byte[] raw = new byte[11 + body.Length]; raw[0] = direction == PacketDirection.ClientToServer ? (byte)0 : (byte)0x7C;
        raw[1] = opcode; raw[10] = 1; BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(2), raw.Length);
        body.CopyTo(raw.AsSpan(11)); return raw;
    }
}
