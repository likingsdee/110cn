using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record SourceSealReport(int FormatVersion, string SnapshotPath, string SourceSha256, long SourceBytes);

internal static class SourceSnapshotSeal
{
    internal static async Task<SourceSealReport> SealAsync(string sourcePath, string snapshotPath, CancellationToken token)
    {
        _ = ProtectedSqliteWorkspace.Root;
        if (!Path.IsPathFullyQualified(sourcePath))
            throw new ArgumentException("The SQLite source path must be absolute.", nameof(sourcePath));
        if (!Path.IsPathFullyQualified(snapshotPath))
            throw new ArgumentException("The sealed snapshot path must be absolute.", nameof(snapshotPath));
        string source = Path.GetFullPath(sourcePath), destination = Path.GetFullPath(snapshotPath);
        token.ThrowIfCancellationRequested();
        using var output = PrivateSqliteOutput.Create(destination);
        if ((File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("The SQLite source must be an ordinary file.");

        SqliteWindowsLoader.Register();
        output.OpenNewFile().Dispose();
        string staging = output.StagingPath;
        await BackupAsync(source, staging, token);
        SealedSqliteSnapshot.RejectSidecars(staging);
        await CheckSnapshotAsync(staging, token);

        string sha256;
        long size;
        using (var file = File.OpenRead(staging))
        {
            size = file.Length;
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        }
        output.Publish(token);
        return new(1, destination, sha256, size);
    }

    private static async Task BackupAsync(string source, string staging, CancellationToken token)
    {
        // The source uses SQLite's normal locking and WAL reader. Immutable
        // mode is only appropriate after the sidecar-free snapshot is sealed.
        using var input = OpenConnection(source, SqliteOpenMode.ReadOnly);
        await input.OpenAsync(token);
        await RequireQueryOnlyAsync(input, token);
        using var output = OpenConnection(staging, SqliteOpenMode.ReadWrite);
        await output.OpenAsync(token);
        using var setup = output.CreateCommand();
        setup.CommandText = "PRAGMA synchronous=FULL";
        await setup.ExecuteNonQueryAsync(token);
        token.ThrowIfCancellationRequested();
        input.BackupDatabase(output);
        token.ThrowIfCancellationRequested();
        setup.CommandText = "PRAGMA journal_mode=DELETE";
        if (await setup.ExecuteScalarAsync(token) is not "delete")
            throw new InvalidDataException("The sealed snapshot did not enter SQLite DELETE journal mode.");
    }

    private static async Task CheckSnapshotAsync(string staging, CancellationToken token)
    {
        using var db = OpenConnection(staging, SqliteOpenMode.ReadOnly);
        await db.OpenAsync(token);
        await RequireQueryOnlyAsync(db, token);
        using var read = db.BeginTransaction(deferred: true);
        SourceSnapshotPlanner.RequireIntegrity(db, read, token);
        using var check = db.CreateCommand();
        check.Transaction = read;
        check.CommandText = "PRAGMA foreign_key_check";
        using (var rows = await check.ExecuteReaderAsync(token))
            if (await rows.ReadAsync(token))
                throw new InvalidDataException("SQLite snapshot failed foreign_key_check.");
        read.Commit();
    }

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = SqliteWindowsLoader.DatabasePath(path), Mode = mode, Pooling = false, ForeignKeys = true
        }.ToString());

    private static async Task RequireQueryOnlyAsync(SqliteConnection db, CancellationToken token)
    {
        using var setup = db.CreateCommand();
        setup.CommandText = "PRAGMA query_only=ON; PRAGMA query_only";
        if (await setup.ExecuteScalarAsync(token) is not 1L)
            throw new InvalidDataException("SQLite did not enforce query-only mode.");
    }
}
