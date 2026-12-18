namespace Serve100.Protocol;

/// <summary>One bounded TCP stream accumulator per direction. Never treats recv as a packet.</summary>
public sealed class FrameAccumulator
{
    private readonly TransportKind _kind;
    private readonly PacketDirection _direction;
    private readonly int _maximum;
    private readonly int _chunkLimit;
    private byte[] _buffer = [];
    private int _count;
    public int BufferedBytes => _count;
    public int Capacity => _maximum + _chunkLimit;
    public byte[] PendingBytes => _buffer.AsSpan(0, _count).ToArray();
    public FrameAccumulator(TransportKind kind, PacketDirection direction, int maximum = WireRules.MaximumFrameBytes, int chunkLimit = 8192)
    {
        if (maximum < WireRules.HeaderSize(kind, direction) || maximum > WireRules.MaximumFrameBytes || chunkLimit is < 1 or > 65536)
            throw new ArgumentOutOfRangeException(nameof(maximum));
        _kind = kind; _direction = direction; _maximum = maximum; _chunkLimit = chunkLimit;
    }
    public IReadOnlyList<byte[]> Push(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > _chunkLimit || bytes.Length > Capacity - _count)
            throw new ProtocolException("Receive buffer budget exceeded");
        int required = _count + bytes.Length;
        if (required > _buffer.Length)
        {
            int size = Math.Min(Capacity, Math.Max(required, Math.Max(_chunkLimit, 2 * _buffer.Length)));
            var larger = new byte[size];
            _buffer.AsSpan(0, _count).CopyTo(larger);
            _buffer = larger;
        }
        bytes.CopyTo(_buffer.AsSpan(_count)); _count += bytes.Length;
        var frames = new List<byte[]>(); int consumed = 0;
        while (_count - consumed >= WireRules.HeaderSize(_kind, _direction))
        {
            var available = _buffer.AsSpan(consumed, _count - consumed);
            int length = WireRules.ValidateDeclaredLength(available, _kind, _direction, _maximum);
            if (available.Length < length) break;
            frames.Add(available[..length].ToArray()); consumed += length;
        }
        if (consumed != 0)
        {
            _buffer.AsSpan(consumed, _count - consumed).CopyTo(_buffer); _count -= consumed;
        }
        return frames;
    }
    public void Complete()
    {
        if (_count != 0) throw new ProtocolException($"Truncated TCP stream: {_count} buffered bytes");
    }
}
