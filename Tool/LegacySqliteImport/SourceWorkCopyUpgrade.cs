using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record SourceWorkCopyReport(string SourceSha256, IReadOnlyList<SourceModulePlan> SourceModules,
    string WorkCopyPath, SourceSnapshotPlan Plan);

internal static class SourceWorkCopyUpgrade
{
    internal static async Task<SourceWorkCopyReport> UpgradeAsync(string snapshotPath, string expectedSha256,
        string workCopyPath, CancellationToken token)
    {
        _ = ProtectedSqliteWorkspace.Root;
        if (!Path.IsPathFullyQualified(workCopyPath))
            throw new ArgumentException("The new work copy path must be absolute.", nameof(workCopyPath));
        string destination = Path.GetFullPath(workCopyPath);
        token.ThrowIfCancellationRequested();
        using var output = PrivateSqliteOutput.Create(destination);

        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, expectedSha256, token);
        string staging = output.StagingPath;
        using (var copy = output.OpenNewFile())
            await source.CopyToAsync(copy, token);

        // Verify the copy before opening any writable SQLite connection.
        (NextSchemaModule Module, string Name, int Version)[] modules;
        using (var copy = await SealedSqliteSnapshot.OpenAsync(staging, source.Sha256, token))
        using (var db = await copy.OpenReadOnlyAsync(token))
        using (var read = db.BeginTransaction(deferred: true))
        {
            SourceSnapshotPlanner.RequireIntegrity(db, read, token);
            modules = SqliteSchemaMigrations.InspectLegacySealedSnapshot(db, read);
            read.Commit();
        }

        var enabled = modules.Select(module => module.Module).Prepend(NextSchemaModule.Foundation).Distinct();
        await UpgradeCopyAsync(staging, enabled, token);
        SealedSqliteSnapshot.RejectSidecars(staging);
        string sha256;
        using (var copiedFile = File.OpenRead(staging))
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(copiedFile, token));
        var plan = await SourceSnapshotPlanner.BuildAsync(staging, sha256, token);
        await source.VerifyAsync(token);
        output.Publish(token);
        return new(source.Sha256, modules.Select(module => new SourceModulePlan(module.Name, module.Version)).ToArray(),
            destination, plan);
    }

    private static async Task UpgradeCopyAsync(string path, IEnumerable<NextSchemaModule> modules, CancellationToken token)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = SqliteWindowsLoader.DatabasePath(path),
            Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true
        }.ToString());
        await db.OpenAsync(token);
        using var setup = db.CreateCommand();
        setup.CommandText = "PRAGMA journal_mode=DELETE";
        if (await setup.ExecuteScalarAsync(token) is not string mode || mode != "delete")
            throw new InvalidDataException("The work copy did not enter SQLite DELETE journal mode.");
        setup.CommandText = "PRAGMA synchronous=FULL";
        await setup.ExecuteNonQueryAsync(token);
        foreach (var module in modules)
            await SqliteSchemaMigrations.InitializeAsync(db, module, token);
    }
}
