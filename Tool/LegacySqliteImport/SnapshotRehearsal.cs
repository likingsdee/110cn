using System.Globalization;
using System.Security.Cryptography;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record SnapshotImportReport(string MigrationId, string SourceSha256, string Database, Guid DatabaseId,
    string Modules, long SourceRows, int Tables, bool Replayed);

internal static class SnapshotRehearsal
{
    internal static async Task<SnapshotImportReport> ImportAsync(string snapshotPath, string sourceSha256,
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        var source = await SourceSnapshotPlanner.ReadSnapshotAsync(snapshotPath, sourceSha256, token);
        var tables = SnapshotTargetMap.Full(source, token);
        string modules = string.Join(',', source.Plan.Modules.Select(module => module.Name));
        var ledger = tables.Select(table => new ImportLedgerEntry(table.Name, table.Digest(token), table.Rows.Count)).ToArray();
        string binding = string.Join('\n', "s9a1-snapshot-rehearsal-v1", factory.ServerUuid.ToString("N"), factory.Database,
            databaseId.ToString("N"), source.Plan.FormatVersion.ToString(CultureInfo.InvariantCulture), source.Plan.SourceSha256,
            modules, string.Join(',', ledger.Select(entry => Convert.ToHexString(entry.Digest))));
        byte[] id = SHA256.HashData(SourceSnapshotPlanner.StrictUtf8.GetBytes(binding));
        var batch = new ImportBatch(modules, id, Convert.FromHexString(source.Plan.SourceSha256), tables, ledger);
        bool replay = await ImportRehearsal.ApplyAsync(factory, databaseId, batch, token);
        return new(Convert.ToHexString(id), source.Plan.SourceSha256, factory.Database, databaseId, modules,
            source.Plan.Tables.Sum(table => table.Rows), tables.Length, replay);
    }
}
