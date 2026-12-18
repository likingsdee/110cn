using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal enum LegacyGmResourceMatch { Unverified, Match, Mismatch }
internal enum LegacyGmQueuePublication { None, Confirmed, Unconfirmed }

internal sealed record LegacyGmStageResources(string? TemplateSha256, string? PvfSha256, bool Eligible);
internal sealed record LegacyGmQueueStage(
    Func<LocalGmMailGrantCommand, CancellationToken, Task<LegacyGmStageResources>> ReadResources,
    Func<LocalGmMailGrantCommand, string, CancellationToken, Task<LocalGmMailOutbox.Entry>> Publish);

internal sealed record LegacyGmSourceBinding(Guid DatabaseId, string SourceDatabaseSha256, string SourcePvfSha256,
    string? LegacyWebSourceIdentity, string TemplateResourceHash);

internal sealed record LegacyGmFrozenIntentProof(int FormatVersion, LegacyGmIntentKind Kind, Guid OperationId,
    LegacyGmSourceBinding Binding, string FrozenJsonSha256, string AuthenticationTag);

internal sealed record LegacyGmReconciliation(LegacyGmReconciliationStatus Status, Guid OperationId,
    LegacyGmResourceMatch ResourceMatch, long? MailId = null, LegacyGmQueuePublication QueuePublication = LegacyGmQueuePublication.None);

/// <summary>Compares authenticated frozen intent bytes with imported facts. Absent is a snapshot fact.</summary>
internal static partial class LegacyGmReceiptReconciler
{
    // The trusted migration caller signs after checking the sealed source and its
    // import provenance. The key and the source filesystem stay with that caller.
    public static LegacyGmFrozenIntentProof Sign(LegacyGmIntentKind kind, Guid operationId, LegacyGmSourceBinding binding,
        ReadOnlySpan<byte> frozenJson, ReadOnlySpan<byte> authenticationKey)
    {
        var proof = new LegacyGmFrozenIntentProof(1, kind, operationId, binding,
            Convert.ToHexString(SHA256.HashData(frozenJson)), "");
        if (!SupportedProof(proof, frozenJson.Length, authenticationKey.Length))
            throw new ArgumentException("Invalid legacy GM freeze evidence.");
        return proof with { AuthenticationTag = Convert.ToHexString(Tag(proof, authenticationKey)) };
    }

    public static async Task<LegacyGmReconciliation> ReconcileAsync(
        MySqlConnectionFactory factory, Guid expectedDatabaseId, LegacyGmFrozenIntentProof proof,
        ReadOnlyMemory<byte> frozenJson, ReadOnlyMemory<byte> authenticationKey, string? currentTemplateResourceHash,
        string? currentPvfSha256, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SupportedProof(proof, frozenJson.Length, authenticationKey.Length))
            return new(LegacyGmReconciliationStatus.Unsupported, proof.OperationId, LegacyGmResourceMatch.Unverified);
        byte[] exact = frozenJson.ToArray();
        if (proof.Binding.DatabaseId != expectedDatabaseId || !IsHash(proof.AuthenticationTag) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(proof.AuthenticationTag), Tag(proof, authenticationKey.Span)) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(proof.FrozenJsonSha256), SHA256.HashData(exact)))
            return new(LegacyGmReconciliationStatus.Mismatch, proof.OperationId, LegacyGmResourceMatch.Unverified);

        return await ReconcileAuthenticatedAsync(factory, expectedDatabaseId, proof.Kind, proof.OperationId, proof.Binding, exact,
            currentTemplateResourceHash, currentPvfSha256, reviewed: null, stage: null, token);
    }

    private static async Task<LegacyGmReconciliation> ReconcileAuthenticatedAsync(MySqlConnectionFactory factory,
        Guid expectedDatabaseId, LegacyGmIntentKind kind, Guid operationId, LegacyGmSourceBinding source, byte[] exact,
        string? currentTemplateResourceHash, string? currentPvfSha256, LegacyGmReviewedBinding? reviewed,
        LegacyGmQueueStage? stage, CancellationToken token)
    {
        var resources = LegacyGmResourceMatch.Unverified;
        bool publicationAttempted = false;
        LegacyGmReconciliation Result(LegacyGmReconciliationStatus status, long? mailId = null,
            LegacyGmQueuePublication publication = LegacyGmQueuePublication.None) =>
            new(status, operationId, resources, mailId, publication);
        try
        {
            var frozen = LegacyGmIntentFacts.ReadFrozenIntent(kind, exact);
            if (frozen is null)
                return Result(LegacyGmReconciliationStatus.Unsupported);
            var intent = frozen.Intent;
            if (intent.OperationId != operationId ||
                (kind == LegacyGmIntentKind.WebRequest && frozen.SourceIdentity != source.LegacyWebSourceIdentity) ||
                (kind == LegacyGmIntentKind.MailOutbox && frozen.ResourceHash != source.TemplateResourceHash))
                return Result(LegacyGmReconciliationStatus.Mismatch);

            var actual = stage is null ? null : await stage.ReadResources(intent, token);
            resources = CompareResources(kind, source, actual?.TemplateSha256 ?? currentTemplateResourceHash,
                actual?.PvfSha256 ?? currentPvfSha256, reviewed is not null);
            await using var db = await factory.OpenAsync(token, dedicated: stage is not null);
            string? lockName = stage is null ? null : MySqlSchemaMigrations.LockName(factory);
            if (lockName is not null)
                await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, lockName, token);
            await using var transaction = await db.BeginTransactionAsync(
                stage is null ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable,
                isReadOnly: stage is null, cancellationToken: token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, stage is null ? "" : " FOR SHARE", token);
            if (state is null)
                return Result(LegacyGmReconciliationStatus.Unavailable);
            if (state.DatabaseId != expectedDatabaseId)
                return Result(LegacyGmReconciliationStatus.Mismatch);
            bool closed = state is
                { Phase: MySqlStoragePhase.Validated, WriterGeneration: 0, WriterConnection: null, WriteAdmissionOpened: false };
            bool active = state is
                { Phase: MySqlStoragePhase.Active, WriterGeneration: > 0, WriteAdmissionOpened: true };
            if ((!closed && !active) || !LegacyGmReviewedProof.IsLocalEntryManifest(state.Modules))
                return Result(LegacyGmReconciliationStatus.Unavailable);

            if (reviewed is not null)
            {
                if (state.Modules != reviewed.Modules)
                    return Result(LegacyGmReconciliationStatus.Mismatch);
                var markerError = await CheckReviewedMarkerAsync(db, transaction, reviewed, active, token);
                if (markerError is { } failure)
                    return Result(failure);
            }

            // V1's original digest is the ledger's byte identity. Only an
            // authenticated v2 proof can select a different normalized seal.
            byte[] ledgerSource = Convert.FromHexString(reviewed?.NormalizedSha256 ?? source.SourceDatabaseSha256);
            if (await CheckImportLedgerAsync(db, transaction, state.Modules, ledgerSource, closed, reviewed, token) is { } ledgerError)
                return Result(ledgerError);

            string key = LegacyGmIntentFacts.ReceiptKey(intent.OperationId);
            bool targetExists = false;
            LocalRewardReceipt? receipt = null;
            long ownerRevision = 0;
            using (var command = db.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT c.id,c.revision,r.receipts_json,0 AS append_no
                    FROM local_entry_characters c
                    LEFT JOIN local_character_receipts r ON r.character_id=c.id
                    WHERE c.account='local'
                    UNION ALL
                    SELECT c.id,c.revision,a.receipts_json,a.append_no
                    FROM local_entry_characters c
                    JOIN local_character_receipt_appends a ON a.character_id=c.id
                    WHERE c.account='local' ORDER BY id,append_no
                    """;
                await using var rows = await command.ExecuteReaderAsync(token);
                ushort? previousOwner = null;
                int expectedAppend = 0;
                while (await rows.ReadAsync(token))
                {
                    ushort owner = checked((ushort)rows.GetInt64(0));
                    if (previousOwner != owner) { previousOwner = owner; expectedAppend = 0; }
                    if (rows.GetInt32(3) != expectedAppend++)
                        return Result(LegacyGmReconciliationStatus.Unavailable);
                    targetExists |= owner == intent.Character;
                    if (rows.IsDBNull(2))
                        return Result(LegacyGmReconciliationStatus.Unavailable);
                    byte[] receiptBytes = rows.GetFieldValue<byte[]>(2);
                    if (rows.GetInt32(3) > 0)
                        _ = MySqlStateStore.ReadAppendReceiptValues(receiptBytes, token);
                    var observed = LegacyGmIntentFacts.ReadReceipt(receiptBytes, intent, key,
                        owner, receipt is not null, reviewed is not null, token);
                    if (observed.Error is { } error)
                        return Result(error);
                    if (observed.Receipt is { } match)
                    {
                        receipt = match;
                        ownerRevision = rows.GetInt64(1);
                    }
                }
            }

            if (!targetExists && (reviewed is null || closed))
                return Result(LegacyGmReconciliationStatus.Mismatch);
            if (receipt is null)
            {
                // Only a closed import snapshot can establish absence. An
                // active target may retain positive durable receipts.
                if (!closed)
                    return Result(LegacyGmReconciliationStatus.Unavailable);
                if (reviewed is not null)
                {
                    var absence = await CheckReviewedAbsenceAsync(db, transaction, frozen, reviewed, resources, token);
                    if (stage is null || absence != LegacyGmReconciliationStatus.Absent)
                        return Result(absence);
                    if (actual is not { Eligible: true, TemplateSha256: { } resourceHash })
                        return Result(LegacyGmReconciliationStatus.Unsupported);

                    await RequireStageFenceAsync(db, transaction, lockName!, token);
                    token.ThrowIfCancellationRequested();
                    publicationAttempted = true;
                    LocalGmMailOutbox.Entry entry;
                    try { entry = await stage.Publish(intent, resourceHash, token); }
                    catch (InvalidDataException)
                    {
                        publicationAttempted = false;
                        return Result(LegacyGmReconciliationStatus.Mismatch);
                    }
                    if (entry.State != "Queued" || entry.Result is not null || entry.Intent != intent ||
                        entry.DatabaseId != expectedDatabaseId || entry.ResourceHash != resourceHash)
                    {
                        publicationAttempted = false;
                        return Result(LegacyGmReconciliationStatus.Mismatch);
                    }
                    await RequireStageFenceAsync(db, transaction, lockName!, token);
                    await transaction.CommitAsync(token);
                    return Result(absence, publication: LegacyGmQueuePublication.Confirmed);
                }
                // The original durable mailbox delivery key also prevents an
                // absent audit row from being mistaken for an unexecuted intent.
                using var delivery = db.CreateCommand();
                delivery.Transaction = transaction;
                bool rowMailbox=await HasRowMailboxAsync(db,transaction,token);
                delivery.CommandText = rowMailbox?"""
                    SELECT 1 FROM local_entry_characters c
                    WHERE account='local' AND (JSON_CONTAINS_PATH(CONVERT(gameplay_json USING utf8mb4),'one',@path)=1 OR EXISTS
                        (SELECT 1 FROM local_character_mail_rows r WHERE r.character_id=c.id AND r.kind=2 AND r.entry_key=UNHEX(SHA2(@deliveryKey,256))
                         AND CAST(JSON_UNQUOTE(JSON_EXTRACT(CONVERT(r.payload USING utf8mb4),'$.Key')) AS BINARY)=@deliveryKey))
                    LIMIT 1
                    """:"SELECT 1 FROM local_entry_characters WHERE account='local' AND JSON_CONTAINS_PATH(CONVERT(gameplay_json USING utf8mb4),'one',@path)=1 LIMIT 1";
                delivery.Parameters.AddWithValue("@path", "$.Mailbox.DeliveryReceipts." + JsonSerializer.Serialize(key));
                delivery.Parameters.AddWithValue("@deliveryKey",System.Text.Encoding.UTF8.GetBytes(key));
                if (await delivery.ExecuteScalarAsync(token) is not null || frozen.State == "Delivered" ||
                    resources == LegacyGmResourceMatch.Mismatch)
                    return Result(LegacyGmReconciliationStatus.Mismatch);
                if (frozen.State == "Rejected" || resources != LegacyGmResourceMatch.Match)
                    return Result(LegacyGmReconciliationStatus.Unsupported);
                return Result(LegacyGmReconciliationStatus.Absent);
            }

            if (closed && reviewed?.ClosedDisposition == LegacyGmClosedDisposition.Absent)
                return Result(LegacyGmReconciliationStatus.Mismatch);
            var validation = LegacyGmIntentFacts.ValidateReceipt(receipt, intent, key, source.TemplateResourceHash,
                ownerRevision, out long mailId);
            if (validation != LegacyGmReconciliationStatus.Ready)
                return Result(validation);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return Result(LegacyGmReconciliationStatus.Ready, mailId);
        }
        catch (Exception error) when (publicationAttempted && error is
            (MySqlException or InvalidOperationException or IOException or TimeoutException or
             UnauthorizedAccessException or OperationCanceledException or System.Security.SecurityException))
        {
            // A filesystem rename cannot commit atomically with this MySQL
            // fence. Preserve any publication and require the same operation ID.
            return Result(LegacyGmReconciliationStatus.Unavailable, publication: LegacyGmQueuePublication.Unconfirmed);
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            token.ThrowIfCancellationRequested();
            return Result(LegacyGmReconciliationStatus.Unsupported);
        }
        catch (Exception error) when (error is MySqlException or InvalidDataException or InvalidOperationException or
            ArgumentException or InvalidCastException or OverflowException or IOException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return Result(LegacyGmReconciliationStatus.Unavailable);
        }
    }

    private static async Task<LegacyGmReconciliationStatus?> CheckImportLedgerAsync(MySqlConnection db,
        MySqlTransaction transaction, string modules, byte[] ledgerSource, bool closed, LegacyGmReviewedBinding? reviewed,
        CancellationToken token)
    {
        var expectedTables = modules.Split(',').SelectMany(MySqlSchemaDefinition.ForModule)
            .Where(table => table.Name != MySqlSchemaMigrations.ReceiptGenerationTable)
            .Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        byte[]? migrationId = null;
        byte[]? reviewedMigration = reviewed is null ? null : Convert.FromHexString(reviewed.MigrationId);
        using var fingerprint = reviewedMigration is null ? null : new LegacyGmLedgerFingerprint(reviewedMigration, ledgerSource);
        string? previousTable = null;
        long batch = 0;
        using var ledger = new MySqlCommand("""
            SELECT batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count
            FROM s9a1_import_ledger ORDER BY batch_no
            """, db, transaction);
        await using (var rows = await ledger.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                byte[] currentMigrationId = rows.GetFieldValue<byte[]>(1);
                byte[] currentSource = rows.GetFieldValue<byte[]>(2);
                byte[] tableBytes = rows.GetFieldValue<byte[]>(3), payload = rows.GetFieldValue<byte[]>(4);
                string table = Encoding.ASCII.GetString(tableBytes);
                long count = rows.GetInt64(5);
                long currentBatch = rows.GetInt64(0);
                bool seen = counts.TryGetValue(table, out long prior);
                if (currentBatch != batch++ || !expectedTables.Contains(table) || count < 0 ||
                    prior > long.MaxValue - count || seen && (table != previousTable || prior == 0 || count == 0) ||
                    !currentSource.AsSpan().SequenceEqual(ledgerSource) ||
                    payload.AsSpan().IndexOfAnyExcept((byte)0) < 0 ||
                    (migrationId is null ? currentMigrationId.AsSpan().IndexOfAnyExcept((byte)0) < 0
                        : !currentMigrationId.AsSpan().SequenceEqual(migrationId)) ||
                    (reviewedMigration is not null && (!currentMigrationId.AsSpan().SequenceEqual(reviewedMigration) || payload.Length != 32)))
                    return LegacyGmReconciliationStatus.Mismatch;
                fingerprint?.Append(currentBatch, currentMigrationId, currentSource, tableBytes, payload, count);
                counts[table] = prior + count;
                migrationId ??= currentMigrationId;
                previousTable = table;
            }
        }
        // Pre-append imports have an authenticated ledger without this new,
        // initially empty table. Keep the original batch sequence and seal.
        const string appends = "local_character_receipt_appends";
        bool legacyReceipts = !counts.ContainsKey(appends) && counts.Count == expectedTables.Count - 1;
        if (counts.Count != expectedTables.Count && !legacyReceipts)
            return LegacyGmReconciliationStatus.Unavailable;
        if (reviewed is not null && (batch != reviewed.Batches || fingerprint!.Finish() != (reviewed.LedgerSha256, reviewed.LedgerRowsSha256)))
            return LegacyGmReconciliationStatus.Mismatch;

        long roles = counts["local_entry_characters"], receipts = counts["local_character_receipts"];
        if (roles != receipts)
            return LegacyGmReconciliationStatus.Mismatch;
        if (closed)
        {
            ledger.CommandText = """
                SELECT (SELECT COUNT(*) FROM local_entry_characters WHERE account='local'),
                       (SELECT COUNT(*) FROM local_character_receipts),
                       (SELECT COUNT(*) FROM local_character_receipt_appends)
                """;
            await using var rows = await ledger.ExecuteReaderAsync(token);
            if (!await rows.ReadAsync(token))
                return LegacyGmReconciliationStatus.Unavailable;
            if (rows.GetInt64(0) != roles || rows.GetInt64(1) != receipts)
                return LegacyGmReconciliationStatus.Mismatch;
            if (rows.GetInt64(2) != counts.GetValueOrDefault(appends))
                return LegacyGmReconciliationStatus.Mismatch;
        }
        return null;
    }

    private static LegacyGmResourceMatch CompareResources(LegacyGmIntentKind kind, LegacyGmSourceBinding source,
        string? templateHash, string? pvfHash, bool requirePvf)
    {
        if (!IsHash(templateHash))
            return LegacyGmResourceMatch.Unverified;
        if (templateHash != source.TemplateResourceHash)
            return LegacyGmResourceMatch.Mismatch;
        if (!requirePvf && kind != LegacyGmIntentKind.WebRequest)
            return LegacyGmResourceMatch.Match;
        if (!IsHash(pvfHash))
            return LegacyGmResourceMatch.Unverified;
        return string.Equals(pvfHash, source.SourcePvfSha256, StringComparison.OrdinalIgnoreCase)
            ? LegacyGmResourceMatch.Match : LegacyGmResourceMatch.Mismatch;
    }

    private static bool SupportedProof(LegacyGmFrozenIntentProof proof, int bytes, int keyLength) =>
        proof.FormatVersion == 1 && proof.Kind is LegacyGmIntentKind.WebRequest or LegacyGmIntentKind.MailOutbox &&
        bytes > 0 && bytes <= (proof.Kind == LegacyGmIntentKind.WebRequest ? 8192 : 16384) && keyLength >= 32 &&
        proof.OperationId != Guid.Empty && proof.Binding is { } source && source.DatabaseId != Guid.Empty &&
        IsHash(source.SourceDatabaseSha256) && IsHash(source.SourcePvfSha256) && IsHash(source.TemplateResourceHash) &&
        (source.LegacyWebSourceIdentity is null ? proof.Kind == LegacyGmIntentKind.MailOutbox : IsHash(source.LegacyWebSourceIdentity)) &&
        IsHash(proof.FrozenJsonSha256);

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static byte[] Tag(LegacyGmFrozenIntentProof proof, ReadOnlySpan<byte> key)
    {
        var source = proof.Binding;
        // The domain and bounded ASCII fields make each signed position unambiguous.
        string signed = string.Join('\n', "S9A1/LegacyGmReceipt/v1",
            ((int)proof.Kind).ToString(CultureInfo.InvariantCulture), proof.OperationId.ToString("N"),
            source.DatabaseId.ToString("N"), source.SourceDatabaseSha256, source.SourcePvfSha256,
            source.LegacyWebSourceIdentity ?? "", source.TemplateResourceHash, proof.FrozenJsonSha256);
        return HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(signed));
    }
}
