using System.Globalization;
using System.Security.Cryptography;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record FoundationImportReport(string MigrationId, string SourceSha256, string PayloadSha256,
    string Database, Guid DatabaseId, long Rows, bool Replayed);

internal static class FoundationRehearsal
{
    internal static async Task<FoundationImportReport> ImportAsync(string snapshotPath, string sourceSha256,
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        var source = await SourceSnapshotPlanner.ReadFoundationAsync(snapshotPath, sourceSha256, token);
        var table = source.Plan.Tables.Single();
        if (table.Name != "foundation_state" || table.Rows != source.Rows.Count)
            throw new InvalidDataException("The sealed Foundation payload does not match its table plan.");

        // Keep the original Foundation rehearsal ledger identity for existing
        // validated targets. The shared writer verifies the same exact rows.
        string binding = string.Join('\n', "s9a1-foundation-rehearsal-v1", factory.ServerUuid.ToString("N"), factory.Database,
            databaseId.ToString("N"), source.Plan.FormatVersion.ToString(CultureInfo.InvariantCulture), source.Plan.SourceSha256,
            table.Sha256, table.Rows.ToString(CultureInfo.InvariantCulture));
        byte[] id = SHA256.HashData(SourceSnapshotPlanner.StrictUtf8.GetBytes(binding));
        var batch = new ImportBatch("foundation", id, Convert.FromHexString(source.Plan.SourceSha256),
            SnapshotTargetMap.Foundation(source.Rows), [new(table.Name, Convert.FromHexString(table.Sha256), table.Rows)]);
        bool replay = await ImportRehearsal.ApplyAsync(factory, databaseId, batch, token);
        return new(Convert.ToHexString(id), source.Plan.SourceSha256, table.Sha256, factory.Database, databaseId, table.Rows, replay);
    }
}
