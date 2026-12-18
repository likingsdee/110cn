using System.Buffers.Binary;
using System.IO.Compression;

namespace Serve100.Protocol;

public static class Compression
{
    public static byte[] Expand(ReadOnlySpan<byte> compressed, int maximum = WireRules.MaximumFrameBytes)
    {
        if (maximum is < 1 or > WireRules.MaximumFrameBytes) throw new ArgumentOutOfRangeException(nameof(maximum));
        if (compressed.Length < 6 || compressed.Length > WireRules.MaximumFrameBytes || (compressed[0] & 15) != 8 || compressed[0] >> 4 > 7
            || ((compressed[0] << 8) | compressed[1]) % 31 != 0 || (compressed[1] & 32) != 0)
            throw new ProtocolException("Invalid zlib header");
        try
        {
            // ZLibStream buffers input. Feed exact bytes so it cannot consume an
            // appended second member/garbage into its hidden read-ahead buffer.
            using var input = new ExactInput(compressed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream(); byte[] buffer = new byte[8192];
            int read;
            while ((read = zlib.Read(buffer)) != 0)
            {
                if (read > maximum - output.Length) throw new ProtocolException("Expanded body exceeds budget");
                output.Write(buffer, 0, read);
            }
            byte[] body = output.ToArray();
            if (input.Position != compressed.Length || Adler32(body) != BinaryPrimitives.ReadUInt32BigEndian(compressed[^4..]))
                throw new ProtocolException("Truncated zlib stream or Adler32 mismatch");
            return body;
        }
        catch (InvalidDataException ex) { throw new ProtocolException("Invalid zlib stream: " + ex.Message); }
    }
    private static uint Adler32(ReadOnlySpan<byte> bytes)
    {
        uint a = 1, b = 0;
        foreach (byte x in bytes) { a = (a + x) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }
    public static byte[] Compress(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > WireRules.MaximumFrameBytes) throw new ProtocolException("Body too large");
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, true)) z.Write(bytes);
        return output.ToArray();
    }
    private sealed class ExactInput(byte[] bytes) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count) => Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        { if(buffer.Length==0 || _position==bytes.Length)return 0;buffer[0]=bytes[_position++];return 1; }
        public override void Flush() { }
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
}
