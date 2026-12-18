using System.Buffers.Binary;
using System.Text;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class PvfTextDiskCacheTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("PVF text disk cache persists UTF-8 and warms without decoding unread records", Roundtrip);
        yield return ("PVF text disk cache reads only complete records from a truncated file", Truncated);
    }

    private static Task Roundtrip()
    {
        string root = Path.Combine(Program.Work, "text-cache-roundtrip");
        const string text = "物品\U0001F600";
        using (var cache = new PvfTextDiskCache(root, "identity"))
        {
            cache.WarmUp();
            cache.TryWrite(1, text, text.Length - 1);
            Check.True(!cache.TryRead(1, text.Length, out _));
            cache.TryWrite(1, text, text.Length);
            Check.True(cache.TryRead(1, text.Length, out var written));
            Check.Equal(text, written);
            cache.TryWrite(1, "duplicate", 16);
            cache.TryWrite(2, "", 0);
        }

        string path = Path.Combine(root, "pvf-text-v2", "IDENTITY.bin");
        // Add an independently encoded v2 record and leave it unread.
        const int payloadSize = 512 * 1024;
        using (var file = File.Open(path, FileMode.Append))
            WriteRecord(file, 3, payloadSize, Encoding.ASCII.GetBytes(new string('x', payloadSize)));
        using var reopened = new PvfTextDiskCache(root, "identity");
        long before = GC.GetAllocatedBytesForCurrentThread();
        reopened.WarmUp();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check.True(allocated < 2L * payloadSize);
        Check.True(!reopened.TryRead(1, text.Length - 1, out _));
        Check.True(reopened.TryRead(1, text.Length, out var loaded));
        Check.Equal(text, loaded);
        Check.True(reopened.TryRead(2, 0, out var empty));
        Check.Equal("", empty);
        Check.True(!reopened.TryRead(3, 0, out _));
        reopened.Dispose();
        reopened.WarmUp();
        reopened.TryWrite(4, "closed", 6);
        Check.True(!reopened.TryRead(1, text.Length, out _));
        using var reopenedAgain = new PvfTextDiskCache(root, "identity");
        Check.True(!reopenedAgain.TryRead(4, 6, out _));
        return Task.CompletedTask;
    }

    private static Task Truncated()
    {
        string root = Path.Combine(Program.Work, "text-cache-truncated");
        string directory = Path.Combine(root, "pvf-text-v2");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "IDENTITY.bin");
        using (var file = File.Create(path))
        {
            file.Write("S9A1PVFTEXT2\0"u8);
            WriteRecord(file, 1, 3, "old"u8);
            WriteRecord(file, 1, 5, "saved"u8);
            WriteRecord(file, 2, 6, "in"u8);
        }
        long length = new FileInfo(path).Length;
        using (var cache = new PvfTextDiskCache(root, "identity"))
        {
            cache.WarmUp();
            Check.True(cache.TryRead(1, 5, out var complete));
            Check.Equal("saved", complete);
            Check.True(!cache.TryRead(2, 8, out _));
            cache.TryWrite(3, "new", 3);
            Check.True(!cache.TryRead(3, 3, out _));
        }
        Check.Equal(length, new FileInfo(path).Length);
        return Task.CompletedTask;
    }

    private static void WriteRecord(Stream file, int index, int declaredLength, ReadOnlySpan<byte> body)
    {
        Span<byte> record = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(record, index);
        BinaryPrimitives.WriteInt32LittleEndian(record[4..], declaredLength);
        file.Write(record);
        file.Write(body);
    }
}
