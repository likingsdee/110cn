using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed class SealedSqliteSnapshot : IDisposable
{
    private static readonly string[] SidecarSuffixes = ["-wal", "-shm", "-journal"];
    private readonly FileStream file;
    private readonly byte[] expectedHash;
    internal string Path { get; }
    internal string Sha256 { get; }
    internal long Size { get; }

    private SealedSqliteSnapshot(string path, byte[] expectedHash)
    {
        Path = path;
        this.expectedHash = expectedHash;
        Sha256 = Convert.ToHexString(expectedHash);
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Size = file.Length;
    }

    internal static async Task<SealedSqliteSnapshot> OpenAsync(string snapshotPath, string expectedSha256,
        CancellationToken token)
    {
        if (!System.IO.Path.IsPathFullyQualified(snapshotPath))
            throw new ArgumentException("The sealed snapshot path must be absolute.", nameof(snapshotPath));
        if (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
            throw new ArgumentException("An expected SHA-256 digest of 64 hexadecimal digits is required.", nameof(expectedSha256));
        string path = System.IO.Path.GetFullPath(snapshotPath);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The sealed snapshot must be an ordinary file.");

        var snapshot = new SealedSqliteSnapshot(path, Convert.FromHexString(expectedSha256));
        try
        {
            await snapshot.VerifyAsync(token);
            return snapshot;
        }
        catch { snapshot.Dispose(); throw; }
    }

    internal async Task VerifyAsync(CancellationToken token)
    {
        RejectSidecars(Path);
        file.Position = 0;
        byte[] actual = await SHA256.HashDataAsync(file, token);
        if (!CryptographicOperations.FixedTimeEquals(actual, expectedHash))
            throw new InvalidDataException("The sealed SQLite snapshot SHA-256 does not match its expected identity.");
        if (file.Length != Size)
            throw new InvalidDataException("The sealed SQLite snapshot size changed.");
        RejectSidecars(Path);
    }

    internal async Task CopyToAsync(Stream destination, CancellationToken token)
    {
        file.Position = 0;
        await file.CopyToAsync(destination, token);
    }

    internal async Task<SqliteConnection> OpenReadOnlyAsync(CancellationToken token)
    {
        _ = ProtectedSqliteWorkspace.Root;
        SqliteWindowsLoader.Register();
        var options = new SqliteConnectionStringBuilder
        {
            // SQLite may otherwise create WAL sidecars even on a read-only
            // open. Immutable is valid only for this verified single-file seal.
            DataSource = ImmutableDataSource(Path),
            Mode = SqliteOpenMode.ReadOnly, Pooling = false, ForeignKeys = true
        };
        var db = new SqliteConnection(options.ToString());
        try
        {
            await db.OpenAsync(token);
            using var setup = db.CreateCommand();
            setup.CommandText = "PRAGMA query_only=ON; PRAGMA query_only";
            if (await setup.ExecuteScalarAsync(token) is not 1L)
                throw new InvalidDataException("SQLite did not enforce query-only mode.");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal static string ImmutableDataSource(string absolutePath)
    {
        // Encode the Windows extended path as the URI path itself. Using
        // System.Uri's normal file URI here loses the Windows long-path prefix.
        string uri = OperatingSystem.IsWindows()
            ? "file:" + Uri.EscapeDataString(SqliteWindowsLoader.DatabasePath(absolutePath))
            : new Uri(absolutePath).AbsoluteUri;
        return uri + "?immutable=1";
    }

    internal static void RejectSidecars(string path)
    {
        foreach (string suffix in SidecarSuffixes)
        {
            try { _ = File.GetAttributes(path + suffix); }
            catch (FileNotFoundException) { continue; }
            throw new InvalidDataException($"SQLite file has a {suffix} sidecar.");
        }
    }

    internal static void DeleteUnpublishedCopy(string path)
    {
        foreach (string suffix in SidecarSuffixes)
            File.Delete(path + suffix);
        File.Delete(path);
    }

    public void Dispose() => file.Dispose();
}
