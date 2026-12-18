using System.Globalization;
using System.Security.Cryptography;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record SnapshotBatchImportReport(string MigrationId, string SourceSha256, string OriginalSha256,
    string Database, Guid DatabaseId, string Modules, long SourceRows, int Tables,
    long Batches, long PreviouslyCommittedBatches, bool Replayed);

internal sealed record SnapshotBatchVerificationReport(string Format, Guid ServerUuid, uint Port, string Database,
    Guid DatabaseId, string Modules, string Phase, long WriterGeneration, bool WriteAdmissionOpened,
    string MigrationId, string OriginalSha256, string NormalizedSha256, string Lineage, string LedgerSha256, long Batches);
internal sealed record RestoredRowsVerificationReport(string Format, string Outcome, BatchDatabaseIdentity Origin,
    BatchDatabaseIdentity Target, string Modules, string Phase, long WriterGeneration, bool WriteAdmissionOpened,
    string MigrationId, string OriginalSha256, string NormalizedSha256, string Lineage, string LedgerSha256, long Batches,
    string BackupManifestSha256, string BackupSha256, string StandaloneProofSha256, string? TargetReviewSha256);
internal sealed record RestoredSnapshotVerificationReport(string Format, string Outcome, RestoredRowsVerificationReport Rows,
    string ComparisonProfile, string CanonicalSha256, long CanonicalBytes);

internal static class SnapshotBatchImport
{
    // This format binds the canonical target mapping, table order and batch limits.
    private const string Format = "s9a1-snapshot-batches-v1";

    internal static Task<SnapshotBatchImportReport> ImportAsync(string snapshotPath, string sourceSha256,
        string? originalSha256, MySqlConnectionFactory factory, Guid databaseId, CancellationToken token,
        string? originalSnapshotPath = null)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        return ImportCoreAsync(snapshotPath, sourceSha256, originalSha256, factory, databaseId, token, originalSnapshotPath, null);
    }

    internal static Task<SnapshotBatchImportReport> ImportReviewedAsync(ReviewedBatchTarget review, string snapshotPath,
        string? originalSnapshotPath, CancellationToken token)
    {
        RequireReviewedSource(review, originalSnapshotPath);
        return ImportCoreAsync(snapshotPath, review.NormalizedSha256, review.OriginalSha256, review.Factory, review.DatabaseId,
            token, originalSnapshotPath, review);
    }

    private static async Task<SnapshotBatchImportReport> ImportCoreAsync(string snapshotPath, string sourceSha256,
        string? originalSha256, MySqlConnectionFactory factory, Guid databaseId, CancellationToken token,
        string? originalSnapshotPath, ReviewedBatchTarget? review)
    {
        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, sourceSha256, token);
        string original = BatchImportTarget.ResolveOriginalSha(source, originalSha256);
        if (originalSnapshotPath is not null)
            await VerifyDerivationAsync(originalSnapshotPath, originalSha256, source.Sha256, token);
        using var spool = SnapshotSpool.Create();
        var (plan, batches) = await PrepareAsync(source, original, BatchDatabaseIdentity.FromFactory(factory, databaseId), spool, token);
        RequireReviewedModules(review, batches);
        var outcome = await BatchImportTarget.ApplyAsync(factory, databaseId, source, batches, token, review);
        return new(Convert.ToHexString(batches.MigrationId), source.Sha256, original, factory.Database, databaseId,
            batches.Modules, plan.Tables.Sum(table => table.Rows), batches.Tables.Count, outcome.Total, outcome.Previous, outcome.Replayed);
    }

    internal static Task<SnapshotBatchVerificationReport> VerifyAsync(string snapshotPath, string sourceSha256,
        string? originalSha256, MySqlConnectionFactory factory, Guid databaseId, CancellationToken token,
        string? originalSnapshotPath = null)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        return VerifyCoreAsync(snapshotPath, sourceSha256, originalSha256, factory, databaseId, token, originalSnapshotPath, null);
    }

    internal static Task<SnapshotBatchVerificationReport> VerifyReviewedAsync(ReviewedBatchTarget review, string snapshotPath,
        string? originalSnapshotPath, CancellationToken token)
    {
        RequireReviewedSource(review, originalSnapshotPath);
        return VerifyCoreAsync(snapshotPath, review.NormalizedSha256, review.OriginalSha256, review.Factory, review.DatabaseId,
            token, originalSnapshotPath, review);
    }

    private static async Task<SnapshotBatchVerificationReport> VerifyCoreAsync(string snapshotPath, string sourceSha256,
        string? originalSha256, MySqlConnectionFactory factory, Guid databaseId, CancellationToken token,
        string? originalSnapshotPath, ReviewedBatchTarget? review)
    {
        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, sourceSha256, token);
        var (original, lineage) = await VerifyLineageAsync(source, originalSha256, originalSnapshotPath, token);
        using var spool = SnapshotSpool.Create();
        var (_, batches) = await PrepareAsync(source, original, BatchDatabaseIdentity.FromFactory(factory, databaseId), spool, token);
        RequireReviewedModules(review, batches);
        var verified = await BatchImportTarget.VerifyAsync(factory, databaseId, source, batches, token, review);
        return new("S9A1-SnapshotBatchVerification/v1", factory.ServerUuid, factory.Port, factory.Database, databaseId,
            batches.Modules, "Validated", 0, false, Convert.ToHexString(batches.MigrationId), original, source.Sha256,
            lineage, verified.LedgerSha256, verified.Total);
    }

    internal static Task<RestoredRowsVerificationReport> VerifyRestoredReviewedAsync(ReviewedBatchTarget review,
        ReviewedRestoreEvidence evidence, string snapshotPath, string? originalSnapshotPath, CancellationToken token) =>
        VerifyRestoredRowsAsync(evidence, snapshotPath, review.NormalizedSha256, review.OriginalSha256,
            review.Factory, review.DatabaseId, token, originalSnapshotPath, review);

    internal static async Task<RestoredRowsVerificationReport> VerifyRestoredRowsAsync(ReviewedRestoreEvidence evidence,
        string snapshotPath, string normalizedSha256, string? originalSha256, MySqlConnectionFactory factory, Guid databaseId,
        CancellationToken token, string? originalSnapshotPath = null, ReviewedBatchTarget? review = null) =>
        (await VerifyRestoredAsync(evidence, snapshotPath, normalizedSha256, originalSha256, factory, databaseId,
            token, originalSnapshotPath, review, null)).Rows;

    internal static async Task<RestoredSnapshotVerificationReport> VerifyRestoredSnapshotAsync(ReviewedRestoreEvidence evidence,
        string snapshotPath, string normalizedSha256, string? originalSha256, MySqlConnectionFactory factory, Guid databaseId,
        Func<HeldVerificationConnection, CancellationToken, Task<CanonicalRedumpResult>> redump, CancellationToken token,
        string? originalSnapshotPath = null, ReviewedBatchTarget? review = null)
    {
        var (rows, dump) = await VerifyRestoredAsync(evidence, snapshotPath, normalizedSha256, originalSha256,
            factory, databaseId, token, originalSnapshotPath, review, redump);
        if (dump is null || dump.Bytes != evidence.BackupBytes || dump.Sha256 != evidence.BackupSha256)
            throw new InvalidDataException("The fresh canonical redump differs from the reviewed backup.");
        return new("S9A1-RestoredSnapshotVerification/v1", "RestoredSnapshotVerified", rows,
            ReviewedRestoreEvidence.ComparisonProfile, dump.Sha256, dump.Bytes);
    }

    internal static async Task<MySqlStorageActivationReport> ActivateReviewedAsync(ReviewedBatchTarget target,
        MySqlReviewedActivationEvidence evidence, ReviewedCandidateArtifact candidate, string snapshotPath,
        string? originalSnapshotPath, string backupDirectory, string reviewedManifestSha256, string restoredLineage,
        CancellationToken token)
    {
        RequireReviewedSource(target, originalSnapshotPath);
        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, target.NormalizedSha256, token);
        var (original, lineage) = await VerifyLineageAsync(source, target.OriginalSha256, originalSnapshotPath, token);
        if (lineage != restoredLineage)
            throw new InvalidDataException("The live SQLite lineage differs from the reviewed restore lineage.");
        using var spool = SnapshotSpool.Create();
        var (_, batches) = await PrepareAsync(source, original, BatchDatabaseIdentity.FromFactory(target.Factory, target.DatabaseId),
            spool, token);
        RequireReviewedModules(target, batches);
        string migrationId = Convert.ToHexString(batches.MigrationId);
        if (migrationId != evidence.MigrationId)
            throw new InvalidDataException("The live import identity differs from the reviewed recovery proof.");
        candidate.RequireCurrentPaths(token);
        return await MySqlStorageActivation.ActivateReviewedImportAsync(target.Factory, target.DatabaseId, batches.Modules,
            backupDirectory, reviewedManifestSha256, evidence, (db, ct) => target.RequireGrantAsync(db, ct),
            VerifyExactAsync, token);

        async Task<MySqlActivationReadback> VerifyExactAsync(MySqlConnection db, MySqlTransaction transaction, CancellationToken ct)
        {
            var readback = await BatchImportTarget.VerifyLockedRowsAsync(db, transaction, source, batches, ct);
            await source.VerifyAsync(ct);
            candidate.RequireCurrentPaths(ct);
            return new(migrationId, readback.LedgerSha256);
        }
    }

    private static async Task<(RestoredRowsVerificationReport Rows, CanonicalRedumpResult? Redump)> VerifyRestoredAsync(
        ReviewedRestoreEvidence evidence, string snapshotPath, string normalizedSha256, string? originalSha256,
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token, string? originalSnapshotPath,
        ReviewedBatchTarget? review, Func<HeldVerificationConnection, CancellationToken, Task<CanonicalRedumpResult>>? redump)
    {
        ImportRehearsal.RequireTarget(factory, databaseId);
        var observed = BatchDatabaseIdentity.FromFactory(factory, databaseId);
        if (observed != evidence.Target ||
            review is not null && (!ReferenceEquals(review.Factory, factory) || review.Modules != evidence.Modules))
            throw new InvalidDataException("The verification endpoint differs from the reviewed disposable restore target.");

        using var source = await SealedSqliteSnapshot.OpenAsync(snapshotPath, normalizedSha256, token);
        var (original, lineage) = await VerifyLineageAsync(source, originalSha256, originalSnapshotPath, token);
        using var spool = SnapshotSpool.Create();
        // Physical identity in the migration ID remains the original target's.
        // The dedicated connection and closed state belong to the restore.
        var (_, batches) = await PrepareAsync(source, original, evidence.Origin, spool, token);
        if (batches.Modules != evidence.Modules)
            throw new InvalidDataException("The source module manifest differs from the reviewed restore.");
        var verified = await BatchImportTarget.VerifyAsync(factory, databaseId, source, batches, token, review, readOnlyGrant: true,
            canonicalRedump: redump);
        var rows = new RestoredRowsVerificationReport("S9A1-RestoredRowsVerification/v1", "RestoredRowsVerified",
            evidence.Origin, observed, batches.Modules,
            "Validated", 0, false, Convert.ToHexString(batches.MigrationId), original, source.Sha256, lineage,
            verified.LedgerSha256, verified.Total, evidence.BackupManifestSha256, evidence.BackupSha256,
            evidence.StandaloneProofSha256, review?.ReviewSha256);
        return (rows, verified.Redump);
    }

    internal static async Task<(string Original, string Lineage)> VerifyLineageAsync(SealedSqliteSnapshot source,
        string? originalSha256, string? originalSnapshotPath, CancellationToken token)
    {
        string original = BatchImportTarget.ResolveOriginalSha(source, originalSha256);
        if (originalSnapshotPath is null)
        {
            if (original != source.Sha256)
                throw new InvalidDataException("Verification requires evidence for a distinct original SQLite seal.");
            return (original, "SameSeal");
        }
        await VerifyDerivationAsync(originalSnapshotPath, originalSha256, source.Sha256, token);
        return (original, "ReproducedUpgrade");
    }

    private static void RequireReviewedSource(ReviewedBatchTarget review, string? originalSnapshotPath)
    {
        if (originalSnapshotPath is null && review.OriginalSha256 != review.NormalizedSha256)
            throw new InvalidDataException("The reviewed import requires the distinct original SQLite seal.");
    }

    private static void RequireReviewedModules(ReviewedBatchTarget? review, PreparedBatches batches)
    {
        if (review is not null && review.Modules != batches.Modules)
            throw new InvalidDataException("The sealed source modules differ from the target review.");
    }

    private static async Task VerifyDerivationAsync(string originalPath, string? originalSha256, string normalizedSha256,
        CancellationToken token)
    {
        if (originalSha256 is null)
            throw new ArgumentException("A prior SQLite seal requires its reviewed SHA-256.");
        string derivedPath = Path.Combine(ProtectedSqliteWorkspace.Root, "derived-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var derived = await SourceWorkCopyUpgrade.UpgradeAsync(originalPath, originalSha256, derivedPath, token);
        try
        {
            if (derived.Plan.SourceSha256 != normalizedSha256)
                throw new InvalidDataException("The normalized SQLite seal differs from the reproduced published upgrade.");
        }
        finally { SealedSqliteSnapshot.DeleteUnpublishedCopy(derivedPath); }
    }

    internal static async Task<(SourceSnapshotPlan Plan, PreparedBatches Batches)> PrepareAsync(
        SealedSqliteSnapshot source, string original, BatchDatabaseIdentity origin,
        SnapshotSpool spool, CancellationToken token)
    {
        var plan = await SourceSnapshotPlanner.ReadSnapshotIntoAsync(source, spool, token);
        string[] tables = spool.Complete(plan);
        string modules = string.Join(',', plan.Modules.Select(module => module.Name));
        string binding = string.Join('\n', Format, origin.ServerUuid.ToString("N"), origin.Database, origin.DatabaseId.ToString("N"),
            plan.FormatVersion.ToString(CultureInfo.InvariantCulture), original, source.Sha256, modules,
            string.Join('\n', plan.Tables.Select(table => $"{table.Name}:{table.Rows.ToString(CultureInfo.InvariantCulture)}:{table.Sha256}")));
        byte[] migrationId = SHA256.HashData(SourceSnapshotPlanner.StrictUtf8.GetBytes(binding));
        var batches = new PreparedBatches(modules, tables, cancellation => spool.ReadBatches(tables, cancellation),
            spool.MaxMappedRowBytes, migrationId);
        return (plan, batches);
    }
}
