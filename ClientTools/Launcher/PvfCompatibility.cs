using System.Buffers.Binary;

// Recognize only the inner NKPI profile of the pinned 97,925,648-byte client.
// The existing client initialization still uses its bundled sk.dat. In raw mode
// the per-region outer AES step is skipped, then normal NKPI parsing continues.
internal static class PvfCompatibility
{
    internal const int OuterDecryptCall = 0x5A9F3D5;
    internal const int OuterDecryptTarget = 0x5076C00;
    internal static bool IsUnwrapped(string path)
    {
        using var input = File.OpenRead(path);
        byte[] header = new byte[48];
        input.ReadExactly(header);
        const string key = "iNfO";
        unchecked
        {
            uint seed = 0x339E9711u * key[0] + 0x393u * (key[3] + 0x393u * (key[2] + 0x393u * key[1]));
            for (int i = 0; i < 48; i += 4)
            {
                uint first = 0x343FDu * seed + 0x269EC3u;
                seed = 0x343FDu * first + 0x269EC3u;
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i)) ^ ((first & 0xFFFF0000u) + (seed >> 16));
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(i), value);
            }
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x69706B6E) return false;
        int files = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(24));
        int body = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(32));
        int groups = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(36));
        int hash = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(40));
        int names = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44));
        if (files <= 0 || body <= 0 || groups <= 0 || hash <= 0 || names <= 0 ||
            48L + files * 24L + groups * 8L + body + hash + names > input.Length)
            throw new InvalidDataException("无封装 PVF 的文件结构不完整，请重新导出。");
        return true;
    }
}
