using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DNF100.Updates;

public static partial class DeltaPatch
{
    // Content boundaries resynchronize after insertions; copying by fixed file offsets alone does not.
    public static async Task<UpdateDelta> CreateAsync(string basePath, string targetPath, string patchPath, CancellationToken token)
    {
        await using var original = new FileStream(basePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024);
        await using var target = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024);
        if (original.Length is <= 0 or > 4L * 1024 * 1024 * 1024 || target.Length is <= 0 or > 4L * 1024 * 1024 * 1024)
            throw new InvalidDataException("差分输入大小不合法。");
        byte[] baseHash = await SHA256.HashDataAsync(original, token);
        byte[] targetHash = await SHA256.HashDataAsync(target, token);
        original.Position = target.Position = 0;
        var chunks = new Dictionary<string, (long Offset, int Count)>(StringComparer.Ordinal);
        foreach (var chunk in ReadChunks(original, token))
            chunks.TryAdd(Convert.ToHexString(SHA256.HashData(chunk.Bytes)), (chunk.Offset, chunk.Bytes.Length));
        using (var output = new FileStream(patchPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            using var writer = new BinaryWriter(output, Encoding.UTF8, true);
            writer.Write("DNFDLT01"u8); writer.Write(original.Length); writer.Write(target.Length);
            writer.Write(baseHash); writer.Write(targetHash);
            foreach (var chunk in ReadChunks(target, token))
            {
                if (chunks.TryGetValue(Convert.ToHexString(SHA256.HashData(chunk.Bytes)), out var match) && match.Count == chunk.Bytes.Length)
                { writer.Write((byte)0); writer.Write(match.Offset); writer.Write(match.Count); }
                else
                { writer.Write((byte)1); writer.Write(chunk.Bytes.Length); writer.Write(chunk.Bytes); }
            }
            writer.Write((byte)255); writer.Flush(); output.Flush(true);
        }
        await using var patch = File.OpenRead(patchPath);
        return new("dnf-copy-v1", original.Length, Convert.ToHexString(baseHash), patch.Length,
            Convert.ToHexString(await SHA256.HashDataAsync(patch, token)));
    }

    private static IEnumerable<(long Offset, byte[] Bytes)> ReadChunks(Stream stream, CancellationToken token)
    {
        byte[] input = new byte[128 * 1024];
        byte[] chunk = new byte[MaximumChunkBytes];
        int count = 0, commands = 0;
        long offset = 0;
        ulong fingerprint = 0;
        int received;
        while ((received = stream.Read(input)) != 0)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < received; i++)
            {
                byte value = input[i];
                chunk[count++] = value;
                fingerprint = unchecked((fingerprint << 1) + Gear[value]);
                if (count < MaximumChunkBytes && (count < 4096 || (fingerprint & 16383) != 0)) continue;
                if (++commands > MaximumCommands) throw new InvalidDataException("差分输入分块过多。");
                yield return (offset, chunk[..count]);
                offset += count; count = 0; fingerprint = 0;
            }
        }
        if (count != 0)
        {
            if (++commands > MaximumCommands) throw new InvalidDataException("差分输入分块过多。");
            yield return (offset, chunk[..count]);
        }
    }

    private static readonly ulong[] Gear = Enumerable.Range(0, 256).Select(value =>
    {
        ulong mixed = (ulong)value + 0x9e3779b97f4a7c15UL;
        mixed = unchecked((mixed ^ (mixed >> 30)) * 0xbf58476d1ce4e5b9UL);
        mixed = unchecked((mixed ^ (mixed >> 27)) * 0x94d049bb133111ebUL);
        return mixed ^ (mixed >> 31);
    }).ToArray();
}
