using System.Globalization;
using System.Security.Cryptography;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record FoundationBatchImportReport(string MigrationId, string SourceSha256, string OriginalSha256,
    string PayloadSha256, string Database, Guid DatabaseId, long Rows, long Batches, long PreviouslyCommittedBatches, bool Replayed);

internal static class FoundationBatchImport
{
    private const string Modules = "foundation";
    // Changing the mapped fields, ordering, or batch boundaries requires a new binding.
    private const string Format = "s9a1-foundation-batches-v1";

    internal static async Task<FoundationBatchImportReport> ImportAsync(string snapshotPath, string sourceSha256,
        string? originalSha256, MySqlConnectionFactory factory, Guid databaseId, CancellationToken token)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, sourceSha256, token);
        string original = BatchImportTarget.ResolveOriginalSha(source, originalSha256);
        using var spool = FoundationSpool.Create();
        var plan = await SourceSnapshotPlanner.ReadFoundationIntoAsync(source, spool, token);
        spool.Complete();
        var table = plan.Tables.Single();
        string binding = string.Join('\n', Format, factory.ServerUuid.ToString("N"), factory.Database, databaseId.ToString("N"),
            plan.FormatVersion.ToString(CultureInfo.InvariantCulture), original, source.Sha256, Modules,
            table.Sha256, table.Rows.ToString(CultureInfo.InvariantCulture));
        byte[] migrationId = SHA256.HashData(SourceSnapshotPlanner.StrictUtf8.GetBytes(binding));
        var batches = new PreparedBatches(Modules, ["foundation_key_buckets", "foundation_state"], spool.ReadBatches,
            spool.MaxMappedRowBytes, migrationId);
        var outcome = await BatchImportTarget.ApplyAsync(factory, databaseId, source, batches, token);
        return new(Convert.ToHexString(migrationId), source.Sha256, original, table.Sha256, factory.Database, databaseId,
            table.Rows, outcome.Total, outcome.Previous, outcome.Replayed);
    }
}
