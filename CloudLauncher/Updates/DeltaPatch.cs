using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DNF100.Updates;

// The format carries no filenames and cannot write outside the caller-owned staged output.
public static partial class DeltaPatch
{
    public const int MaximumChunkBytes = 64 * 1024;
    public const int MaximumCommands = 1_000_000;

    public static async Task ApplyAsync(string basePath, string patchPath, string outputPath, UpdateFile target, UpdateDelta delta, CancellationToken token)
    {
        await using var original = new FileStream(basePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous);
        await using var patch = new FileStream(patchPath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous);
        if (original.Length != delta.BaseSize || patch.Length != delta.Size ||
            !Convert.ToHexString(await SHA256.HashDataAsync(original, token)).Equals(delta.BaseSha256, StringComparison.OrdinalIgnoreCase) ||
            !Convert.ToHexString(await SHA256.HashDataAsync(patch, token)).Equals(delta.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVF 差分基线或补丁摘要不匹配。");
        patch.Position = 0;
        using var reader = new BinaryReader(patch, Encoding.UTF8, true);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("DNFDLT01"u8) || reader.ReadInt64() != delta.BaseSize || reader.ReadInt64() != target.Size ||
            !Convert.ToHexString(reader.ReadBytes(32)).Equals(delta.BaseSha256, StringComparison.OrdinalIgnoreCase) ||
            !Convert.ToHexString(reader.ReadBytes(32)).Equals(target.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVF 差分头与可信清单不匹配。");
        await using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[MaximumChunkBytes];
        long written = 0;
        int commands = 0;
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            int kind = patch.ReadByte();
            if (kind == 255) break;
            if (++commands > MaximumCommands) throw new InvalidDataException("PVF 差分命令过多。");
            if (kind is not (0 or 1)) throw new InvalidDataException("PVF 差分命令无效或被截断。");
            long offset = kind == 0 ? reader.ReadInt64() : 0;
            int count = reader.ReadInt32();
            if (count is <= 0 or > MaximumChunkBytes || written > target.Size - count ||
                (kind == 0 && (offset < 0 || offset > original.Length - count)))
                throw new InvalidDataException("PVF 差分命令超出文件边界。");
            Stream input = kind == 0 ? original : patch;
            if (kind == 0) original.Position = offset;
            await input.ReadExactlyAsync(buffer.AsMemory(0, count), token);
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            written += count;
        }
        if (written != target.Size || patch.Position != patch.Length ||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(target.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PVF 差分重建校验失败。");
        await output.FlushAsync(token);
        output.Flush(true);
    }
}
