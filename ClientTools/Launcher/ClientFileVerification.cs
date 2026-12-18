using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

// This receipt is a startup performance shortcut, like the server's preflight
// receipt, not a tamper-proof signature. --check must always hash the files.
// User-replaceable PVF resources never participate in this receipt.
internal static class ClientFileVerification
{
    internal readonly record struct PinnedFile(string Name, string Hash);
    internal readonly record struct Result(bool Cached, long ElapsedMilliseconds);
    private sealed record FileStamp(string Path, string Hash, long Length, ulong Creation,
        ulong LastWrite, uint Attributes, uint Volume, ulong FileId);
    private sealed record Receipt(int Schema, string Project, string Client, FileStamp[] Files);
    private const int Schema = 1;
    private static readonly PinnedFile[] PinnedFiles =
    {
        new("DNF.exe", "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B"),
        new("DNFBase.dll", "5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA"),
        new("TenProxy.dll", "8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3")
    };

    internal static Result Verify(string root, string client, bool force, Action<string> log) =>
        VerifyFiles(root, client, PinnedFiles, force, log);

    // A separate pin set lets the small-file regression harness exercise the
    // production cache and locking code without touching the real client.
    internal static Result VerifyFiles(string root, string client, IReadOnlyList<PinnedFile> pins,
        bool force, Action<string> log)
    {
        var timer = Stopwatch.StartNew();
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        client = Path.TrimEndingDirectorySeparator(Path.GetFullPath(client));
        string cache = Path.Combine(root, "runtime", "cache", "client-file-verification.json");
        var streams = new List<FileStream>(pins.Count);
        try
        {
            var stamps = new FileStamp[pins.Count];
            for (int i = 0; i < pins.Count; i++)
            {
                string path = Path.GetFullPath(Path.Combine(client, pins[i].Name));
                // Hold all three handles until the receipt is committed. On
                // Windows this also refuses concurrent writes or replacement,
                // including writers that were already open before this call.
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.SequentialScan);
                streams.Add(stream);
                stamps[i] = Stamp(stream, path, pins[i].Hash);
            }

            var expected = new Receipt(Schema, root, client, stamps);
            if (!force && Matches(ReadReceipt(cache), expected))
            {
                log($"CLIENT_FILES_VERIFY PASS cached-metadata files={pins.Count} elapsedMs={timer.ElapsedMilliseconds}");
                return new Result(true, timer.ElapsedMilliseconds);
            }

            // Invalidate before hashing, so interruption or failure can never
            // leave a previous successful receipt authorizing a later launch.
            Invalidate(cache);
            for (int i = 0; i < pins.Count; i++)
            {
                log($"CLIENT_FILES_HASH file={pins[i].Name}");
                string actual = Convert.ToHexString(SHA256.HashData(streams[i]));
                if (!string.Equals(actual, pins[i].Hash, StringComparison.Ordinal))
                    throw new IOException("客户端文件版本不匹配：" + pins[i].Name);
                if (stamps[i] != Stamp(streams[i], stamps[i].Path, pins[i].Hash))
                    throw new IOException("客户端文件在校验期间发生变化：" + pins[i].Name);
            }

            WriteReceipt(cache, expected, log);
            log($"CLIENT_FILES_VERIFY PASS full-sha256 files={pins.Count} forced={force} elapsedMs={timer.ElapsedMilliseconds}");
            return new Result(false, timer.ElapsedMilliseconds);
        }
        catch (Exception error)
        {
            try { Invalidate(cache); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                throw new IOException("客户端校验失败，且无法清除校验缓存：" + cache,
                    new AggregateException(error, cleanupError));
            }
            throw;
        }
        finally
        {
            foreach (var stream in streams) stream.Dispose();
        }
    }

    private static Receipt? ReadReceipt(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 64 * 1024) return null;
            return JsonSerializer.Deserialize<Receipt>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void Invalidate(string path)
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }

    private static bool Matches(Receipt? actual, Receipt expected) =>
        actual is not null && actual.Schema == expected.Schema &&
        actual.Project == expected.Project && actual.Client == expected.Client &&
        actual.Files is not null && actual.Files.SequenceEqual(expected.Files);

    private static void WriteReceipt(string path, Receipt receipt, Action<string> log)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, receipt);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Successful full verification is sufficient to launch even if
            // this optional optimization cannot be persisted.
            log("CLIENT_FILES_CACHE unavailable: " + error.Message);
        }
        finally
        {
            try { Invalidate(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log("CLIENT_FILES_CACHE temporary cleanup failed: " + error.Message);
            }
        }
    }

    private static FileStamp Stamp(FileStream stream, string path, string hash)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取客户端文件属性：" + path);
            return new FileStamp(path, hash, checked((long)Combine(info.SizeHigh, info.SizeLow)),
                Combine(info.CreationHigh, info.CreationLow), Combine(info.WriteHigh, info.WriteLow),
                info.Attributes, info.Volume, Combine(info.IndexHigh, info.IndexLow));
        }
        var file = new FileInfo(path);
        return new FileStamp(path, hash, file.Length, (ulong)file.CreationTimeUtc.Ticks,
            (ulong)file.LastWriteTimeUtc.Ticks, (uint)file.Attributes, 0, 0);
    }

    private static ulong Combine(uint high, uint low) => ((ulong)high << 32) | low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
