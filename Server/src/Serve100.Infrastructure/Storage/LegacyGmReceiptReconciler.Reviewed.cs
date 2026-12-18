using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class LegacyGmReceiptReconciler
{
    // The persisted Foundation key stayed at v1 when the marker payload changed.
    private static readonly byte[] ActivationKey = "storage-activation/mysql-v1"u8.ToArray();
    private static readonly byte[] ActivationKeyHash = SHA256.HashData(ActivationKey);

    private sealed record ReviewedMarker(string Policy, Guid DatabaseId, Guid ServerUuid, string Database, uint Port,
        string Modules, long PreviousWriterGeneration, long WriterGeneration, string ManifestSha256, string BackupSha256,
        string? SourceSha256, string? MigrationId, MySqlReviewedActivationEvidence Review);

    internal static Task<LegacyGmReconciliation> ReconcileReviewedAsync(MySqlConnectionFactory factory,
        Guid expectedDatabaseId, LegacyGmReviewedProof proof, ReadOnlyMemory<byte> frozenJson, ReadOnlyMemory<byte> authenticationKey,
        string? currentTemplateResourceHash, string? currentPvfSha256, CancellationToken token) =>
        ReconcileReviewedCoreAsync(factory, expectedDatabaseId, proof, frozenJson, authenticationKey,
            currentTemplateResourceHash, currentPvfSha256, stage: null, token);

    internal static Task<LegacyGmReconciliation> StageReviewedAsync(MySqlConnectionFactory factory,
        Guid expectedDatabaseId, LegacyGmReviewedProof proof, ReadOnlyMemory<byte> frozenJson, ReadOnlyMemory<byte> authenticationKey,
        LegacyGmQueueStage stage, CancellationToken token) =>
        ReconcileReviewedCoreAsync(factory, expectedDatabaseId, proof, frozenJson, authenticationKey, null, null, stage, token);

    private static async Task<LegacyGmReconciliation> ReconcileReviewedCoreAsync(MySqlConnectionFactory factory,
        Guid expectedDatabaseId, LegacyGmReviewedProof proof, ReadOnlyMemory<byte> frozenJson, ReadOnlyMemory<byte> authenticationKey,
        string? currentTemplateResourceHash, string? currentPvfSha256, LegacyGmQueueStage? stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!proof.HasValidShape() || frozenJson.Length <= 0 ||
            frozenJson.Length > (proof.Kind == LegacyGmIntentKind.WebRequest ? 8192 : 16384) || authenticationKey.Length != 32)
            return new(LegacyGmReconciliationStatus.Unsupported, proof.OperationId, LegacyGmResourceMatch.Unverified);

        var binding = proof.Binding;
        byte[] exact = frozenJson.ToArray();
        if (binding.DatabaseId != expectedDatabaseId || binding.ServerUuid != factory.ServerUuid ||
            binding.Port != factory.Port || binding.Database != factory.Database || !proof.Authentic(exact, authenticationKey.Span))
            return new(LegacyGmReconciliationStatus.Mismatch, proof.OperationId, LegacyGmResourceMatch.Unverified);

        var source = new LegacyGmSourceBinding(binding.DatabaseId, binding.OriginalSha256, binding.SourcePvfSha256,
            binding.LegacyWebSourceIdentity, binding.TemplateResourceHash);
        return await ReconcileAuthenticatedAsync(factory, expectedDatabaseId, proof.Kind, proof.OperationId, source, exact,
            currentTemplateResourceHash, currentPvfSha256, binding, stage, token);
    }

    private static async Task RequireStageFenceAsync(MySqlConnection db, MySqlTransaction transaction, string name, CancellationToken token)
    {
        using var command = new MySqlCommand("SELECT IS_USED_LOCK(@name)=CONNECTION_ID()", db, transaction);
        command.Parameters.AddWithValue("@name", name);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 1)
            throw new InvalidOperationException("The reviewed GM stage lost its MySQL maintenance lock.");
    }

    private static async Task<LegacyGmReconciliationStatus?> CheckReviewedMarkerAsync(MySqlConnection db,
        MySqlTransaction transaction, LegacyGmReviewedBinding binding, bool active, CancellationToken token)
    {
        using var command = new MySqlCommand("""
            SELECT ordinal,`key`,`value` FROM foundation_state WHERE key_hash=@hash ORDER BY ordinal
            """, db, transaction);
        command.Parameters.AddWithValue("@hash", ActivationKeyHash);
        await using var rows = await command.ExecuteReaderAsync(token);
        if (!await rows.ReadAsync(token))
            return active ? LegacyGmReconciliationStatus.Unavailable : null;
        if (!active || rows.GetInt64(0) != 1 || !rows.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(ActivationKey) ||
            rows.GetBytes(2, 0, null, 0, 0) is <= 0 or > 65_536)
            return LegacyGmReconciliationStatus.Mismatch;

        byte[] bytes = rows.GetFieldValue<byte[]>(2);
        if (await rows.ReadAsync(token))
            return LegacyGmReconciliationStatus.Mismatch;
        _ = LegacyGmIntentFacts.StrictUtf8.GetCharCount(bytes);
        var marker = JsonSerializer.Deserialize<ReviewedMarker>(bytes, LegacyGmReviewedProof.StrictJson);
        // The proof can be issued before activation. Match the signed approval
        // and import identities to the durable reviewed marker, at any later generation.
        if (marker?.Review is not { } review || marker.Policy != "storage-activation/mysql-v2" ||
            marker.DatabaseId != binding.DatabaseId || marker.ServerUuid != binding.ServerUuid ||
            marker.Port != binding.Port || marker.Database != binding.Database || marker.Modules != binding.Modules ||
            marker.PreviousWriterGeneration != 0 || marker.WriterGeneration != 1 ||
            marker.SourceSha256 != binding.NormalizedSha256 || marker.MigrationId != binding.MigrationId ||
            review.ReviewSha256 != binding.ApprovalSha256 || review.OriginalSha256 != binding.OriginalSha256 ||
            review.NormalizedSha256 != binding.NormalizedSha256 || review.MigrationId != binding.MigrationId ||
            review.LedgerSha256 != binding.LedgerSha256 || marker.BackupSha256 != review.RestoredBackupSha256 ||
            !LegacyGmReviewedProof.IsDigest(marker.ManifestSha256) || !LegacyGmReviewedProof.IsDigest(marker.BackupSha256) ||
            !LegacyGmReviewedProof.IsDigest(review.StandaloneRestoreProofSha256) ||
            !LegacyGmReviewedProof.IsDigest(review.RestoredSourceProofSha256) ||
            !LegacyGmReviewedProof.IsDigest(review.CandidateManifestSha256) ||
            !LegacyGmReviewedProof.IsDigest(review.HostAssemblySha256) || !LegacyGmReviewedProof.IsDigest(review.PvfSha256))
            return LegacyGmReconciliationStatus.Mismatch;
        return null;
    }

    private static async Task<LegacyGmReconciliationStatus> CheckReviewedAbsenceAsync(MySqlConnection db,
        MySqlTransaction transaction, LegacyGmFrozenIntent frozen, LegacyGmReviewedBinding binding,
        LegacyGmResourceMatch resources, CancellationToken token)
    {
        if (binding.ClosedDisposition != LegacyGmClosedDisposition.Absent || frozen.State == "Delivered" ||
            resources == LegacyGmResourceMatch.Mismatch)
            return LegacyGmReconciliationStatus.Mismatch;
        if (!frozen.CanEstablishAbsence || resources != LegacyGmResourceMatch.Match)
            return LegacyGmReconciliationStatus.Unsupported;

        // SQL JSON lookup can normalize duplicate properties. Inspect the raw
        // mailbox paths and refuse ambiguity without changing unrelated JSON.
        bool rowMailbox=await HasRowMailboxAsync(db,transaction,token);
        string source=rowMailbox
            ?$"SELECT {MySqlStateStore.MailboxGameplaySql()},mh.payload IS NOT NULL FROM local_entry_characters c {MySqlStateStore.MailHeaderJoin} WHERE c.account='local' ORDER BY c.id"
            :"SELECT gameplay_json FROM local_entry_characters WHERE account='local' ORDER BY id";
        using var command = new MySqlCommand(source, db, transaction);
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
            if (LegacyGmIntentFacts.HasReviewedDelivery(rows.GetFieldValue<byte[]>(0), frozen.Intent.OperationId, token, rowMailbox && rows.GetBoolean(1)))
                return LegacyGmReconciliationStatus.Mismatch;
        return LegacyGmReconciliationStatus.Absent;
    }

    private static async Task<bool> HasRowMailboxAsync(MySqlConnection db,MySqlTransaction transaction,CancellationToken token)
    {
        using var command=new MySqlCommand("SELECT format_version FROM s9a1_storage_state WHERE singleton=1",db,transaction);
        return Convert.ToInt32(await command.ExecuteScalarAsync(token))>=6;
    }
}
