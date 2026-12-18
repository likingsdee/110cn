using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal sealed record MySqlStorageActivationReport(Guid DatabaseId, string Modules, long WriterGeneration,
    string ManifestSha256, string BackupSha256, string? SourceSha256, string? MigrationId, bool Replayed,
    string? ActivationMarkerSha256 = null);

internal sealed record MySqlReviewedActivationEvidence(string ReviewSha256, string OriginalSha256, string NormalizedSha256,
    string MigrationId, string LedgerSha256, string RestoredBackupSha256, string StandaloneRestoreProofSha256,
    string RestoredSourceProofSha256, string CandidateManifestSha256, string HostAssemblySha256, string? PvfSha256);

internal sealed record MySqlActivationReadback(string MigrationId, string LedgerSha256);
internal sealed record MySqlFirstWriterProof(string MarkerSha256, string HostAssemblySha256, string? PvfSha256);

internal static partial class MySqlStorageActivation
{
    private const string MarkerPolicy = "storage-activation/mysql-v1";
    private const string ReviewedMarkerPolicy = "storage-activation/mysql-v2";
    private const string ManifestFile = "manifest.json";
    private const string PayloadFile = "backup.sql";
    private static readonly byte[] MarkerKey = Encoding.UTF8.GetBytes(MarkerPolicy);
    private static readonly byte[] MarkerHash = SHA256.HashData(MarkerKey);
    private static readonly JsonSerializerOptions BackupJson = new() { AllowDuplicateProperties = false };

    // The caller supplies the manifest digest from reviewed recovery evidence.
    // This operation binds the bytes and provenance to the target. The operator
    // workflow separately establishes restore equivalence and cutover readiness.
    internal static Task<MySqlStorageActivationReport> ActivateAsync(MySqlConnectionFactory factory,
        Guid databaseId, string modules, string backupDirectory, string reviewedManifestSha256,
        string? expectedSealedSourceSha256, CancellationToken token) =>
        ActivateCoreAsync(factory, databaseId, modules, backupDirectory, reviewedManifestSha256, expectedSealedSourceSha256,
            null, null, null, token);

    // The offline caller verifies the pinned recovery and candidate artifacts.
    // Only it can reproduce the sealed SQLite mapping inside our transaction.
    internal static Task<MySqlStorageActivationReport> ActivateReviewedImportAsync(MySqlConnectionFactory factory,
        Guid databaseId, string modules, string backupDirectory, string reviewedManifestSha256,
        MySqlReviewedActivationEvidence review, Func<MySqlConnection, CancellationToken, Task> requireAccess,
        Func<MySqlConnection, MySqlTransaction, CancellationToken, Task<MySqlActivationReadback>> verifyExact,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(requireAccess);
        ArgumentNullException.ThrowIfNull(verifyExact);
        review = NormalizeReview(review, modules);
        return ActivateCoreAsync(factory, databaseId, modules, backupDirectory, reviewedManifestSha256,
            review.NormalizedSha256, review, requireAccess, verifyExact, token);
    }

    private static async Task<MySqlStorageActivationReport> ActivateCoreAsync(MySqlConnectionFactory factory,
        Guid databaseId, string modules, string backupDirectory, string reviewedManifestSha256,
        string? expectedSealedSourceSha256, MySqlReviewedActivationEvidence? review,
        Func<MySqlConnection, CancellationToken, Task>? requireAccess,
        Func<MySqlConnection, MySqlTransaction, CancellationToken, Task<MySqlActivationReadback>>? verifyExact,
        CancellationToken token)
    {
        if (databaseId == Guid.Empty)
            throw new ArgumentException("A MySQL logical database identity is required.", nameof(databaseId));
        ArgumentException.ThrowIfNullOrWhiteSpace(modules);
        token.ThrowIfCancellationRequested();
        byte[] reviewedSha = ParseSha256(reviewedManifestSha256, "reviewed backup manifest");
        byte[]? sourceSha = expectedSealedSourceSha256 is null ? null
            : ParseSha256(expectedSealedSourceSha256, "sealed source");
        string directory = Path.GetFullPath(backupDirectory);
        RequireRegularPath(directory, directoryExpected: true);
        await using var manifest = OpenBackupFile(directory, ManifestFile);
        await using var payload = OpenBackupFile(directory, PayloadFile);
        var backup = await ReadBackupAsync(manifest, payload, reviewedSha, factory, databaseId, modules, token,
            deterministic: review is not null);
        if (review is not null && backup.BackupSha256 != review.RestoredBackupSha256)
            throw new InvalidDataException("The restored backup digest differs from the reviewed activation backup.");

        var db = await factory.OpenAsync(token, dedicated: true);
        MySqlTransaction? transaction = null;
        Exception? failure = null;
        try
        {
            if (requireAccess is not null)
                await requireAccess(db, token);
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, MySqlSchemaMigrations.LockName(factory), token);
            using (var port = new MySqlCommand("SELECT @@port", db))
                if (Convert.ToInt32(await port.ExecuteScalarAsync(token)) != backup.Port)
                    throw new InvalidDataException("The reviewed backup identifies a different MySQL endpoint.");
            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, modules, token);
            // In the reviewed path, the exact readback must hold its InnoDB
            // read locks until the admission marker commits.
            transaction = await db.BeginTransactionAsync(
                review is null ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable, token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, " FOR UPDATE", token);
            if (state is null || state.DatabaseId != databaseId || state.Modules != modules)
                throw new InvalidDataException("The activation target's logical identity or module manifest differs.");

            long nextGeneration = checked(backup.WriterGeneration + 1);
            bool replay = state.Phase == MySqlStoragePhase.Active && state.WriteAdmissionOpened &&
                state.WriterGeneration == nextGeneration && state.WriterConnection is null;
            if (!replay && (state.Phase != MySqlStoragePhase.Validated || state.WriteAdmissionOpened ||
                state.WriterGeneration != backup.WriterGeneration || state.WriterConnection is not null))
                throw new InvalidDataException("Activation requires a validated target with the reviewed generation and a closed writer gate.");

            string? migrationId = null;
            if (sourceSha is null)
            {
                if (!MySqlReleaseInitialization.IsReleaseManifest(modules))
                    throw new InvalidDataException("A fresh release activation requires the local-entry module manifest.");
                await MySqlReleaseInitialization.VerifyPristineAsync(db, transaction,
                    MySqlReleaseInitialization.CreateMarker(databaseId), replay ? 2 : 1, token);
            }
            else if (review is not null && !replay)
            {
                var live = await verifyExact!(db, transaction, token);
                if (live.MigrationId != review.MigrationId || live.LedgerSha256 != review.LedgerSha256)
                    throw new InvalidDataException("The exact live readback differs from the reviewed import.");
                migrationId = live.MigrationId;
            }
            else
            {
                migrationId = await VerifyImportLedgerAsync(db, transaction, modules, sourceSha, verifyLiveCounts: !replay, token);
            }

            string? source = sourceSha is null ? null : Convert.ToHexString(sourceSha);
            byte[] marker = review is null ? JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = MarkerPolicy, DatabaseId = databaseId, factory.ServerUuid, factory.Database, backup.Port,
                Modules = modules, PreviousWriterGeneration = backup.WriterGeneration, WriterGeneration = nextGeneration,
                backup.ManifestSha256, backup.BackupSha256, SourceSha256 = source, MigrationId = migrationId
            }) : JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = ReviewedMarkerPolicy, DatabaseId = databaseId, factory.ServerUuid, factory.Database, backup.Port,
                Modules = modules, PreviousWriterGeneration = backup.WriterGeneration, WriterGeneration = nextGeneration,
                backup.ManifestSha256, backup.BackupSha256, SourceSha256 = source, MigrationId = migrationId, Review = review
            });

            if (!replay)
            {
                await InsertMarkerAsync(db, transaction, marker, token);
                await OpenAdmissionAsync(db, transaction, state, nextGeneration, token);
            }
            await VerifyMarkerAsync(db, transaction, marker, token);
            var expected = state with
            {
                Phase = MySqlStoragePhase.Active, WriterGeneration = nextGeneration, WriteAdmissionOpened = true
            };
            if (await MySqlSchemaMigrations.ReadStateAsync(db, transaction, "", token) != expected)
                throw new InvalidDataException("The activation state differs from the expected readback.");

            token.ThrowIfCancellationRequested();
            // A lost COMMIT result is resolved by a new exact invocation before
            // a writer starts, or by inspecting the durable MySQL activation state.
            await transaction.CommitAsync(CancellationToken.None);
            return new(databaseId, modules, nextGeneration, backup.ManifestSha256, backup.BackupSha256, source, migrationId, replay,
                review is null ? null : Convert.ToHexString(SHA256.HashData(marker)));
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            catch (Exception cleanup) when (failure is not null)
            {
                failure.Data["MySqlActivationTransactionCleanup"] = cleanup.GetType().FullName;
            }
            finally
            {
                try { await db.DisposeAsync(); }
                catch (Exception cleanup) when (failure is not null)
                {
                    failure.Data["MySqlActivationConnectionCleanup"] = cleanup.GetType().FullName;
                }
            }
        }
    }

    private sealed record BackupManifest(string? Format, string? RecoveryMode, Guid DatabaseId, Guid ServerUuid,
        string? ServerVersion, int Port, string? Database, string? Modules, string? Phase, long? WriterGeneration,
        string? Payload, long Bytes, string? Sha256, string? ComparisonProfile);

    private sealed record BackupEvidence(int Port, long WriterGeneration, string ManifestSha256, string BackupSha256);

    private static async Task<BackupEvidence> ReadBackupAsync(FileStream manifestFile, FileStream payloadFile,
        byte[] reviewedSha, MySqlConnectionFactory factory, Guid databaseId, string modules, CancellationToken token,
        bool deterministic)
    {
        if (manifestFile.Length is <= 0 or > 65_536)
            throw new InvalidDataException("The reviewed MySQL backup manifest has an invalid size.");
        byte[] bytes = new byte[checked((int)manifestFile.Length)];
        await manifestFile.ReadExactlyAsync(bytes, token);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(reviewedSha))
            throw new InvalidDataException("The MySQL backup manifest differs from the reviewed digest.");

        BackupManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<BackupManifest>(bytes, BackupJson); }
        catch (JsonException error) { throw new InvalidDataException("The reviewed MySQL backup manifest is malformed.", error); }
        if (manifest is null || manifest.Format != "S9A1-MySqlBackup/v1" || manifest.RecoveryMode != "FullSnapshot" ||
            manifest.DatabaseId != databaseId || manifest.ServerUuid != factory.ServerUuid ||
            manifest.Database != factory.Database || manifest.Modules != modules ||
            manifest.Phase != "Validated" || manifest.WriterGeneration != 0 || manifest.Port is < 1 or > 65535 ||
            !Regex.IsMatch(manifest.ServerVersion ?? "", @"\A8\.4\.\d+(?:-log)?\z", RegexOptions.CultureInvariant) ||
            manifest.Payload != PayloadFile || manifest.Bytes <= 0 ||
            deterministic && manifest.ComparisonProfile != "mysqldump-primary-key/v1")
            throw new InvalidDataException("The reviewed backup does not identify this validated MySQL target.");

        byte[] payloadSha = ParseSha256(manifest.Sha256, "backup payload");
        if (payloadFile.Length != manifest.Bytes ||
            !(await SHA256.HashDataAsync(payloadFile, token)).AsSpan().SequenceEqual(payloadSha))
            throw new InvalidDataException("The MySQL backup payload differs from the reviewed manifest.");
        return new(manifest.Port, manifest.WriterGeneration.Value, Convert.ToHexString(reviewedSha), Convert.ToHexString(payloadSha));
    }

    private static MySqlReviewedActivationEvidence NormalizeReview(MySqlReviewedActivationEvidence review, string modules)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentException.ThrowIfNullOrWhiteSpace(modules);
        if (modules.Split(',').Contains("local-entry", StringComparer.Ordinal) != (review.PvfSha256 is not null))
            throw new InvalidDataException("The reviewed candidate PVF must match the local-entry module scope.");
        return review with
        {
            ReviewSha256 = Canonical(review.ReviewSha256, "activation review"),
            OriginalSha256 = Canonical(review.OriginalSha256, "original SQLite seal"),
            NormalizedSha256 = Canonical(review.NormalizedSha256, "normalized SQLite seal"),
            MigrationId = Canonical(review.MigrationId, "import migration identity"),
            LedgerSha256 = Canonical(review.LedgerSha256, "import ledger"),
            RestoredBackupSha256 = Canonical(review.RestoredBackupSha256, "restored backup payload"),
            StandaloneRestoreProofSha256 = Canonical(review.StandaloneRestoreProofSha256, "standalone restore proof"),
            RestoredSourceProofSha256 = Canonical(review.RestoredSourceProofSha256, "restored source proof"),
            CandidateManifestSha256 = Canonical(review.CandidateManifestSha256, "candidate manifest"),
            HostAssemblySha256 = Canonical(review.HostAssemblySha256, "candidate Host assembly"),
            PvfSha256 = review.PvfSha256 is null ? null : Canonical(review.PvfSha256, "candidate PVF")
        };

        static string Canonical(string value, string description) => Convert.ToHexString(ParseSha256(value, description));
    }

    private sealed record ActivationMarkerHeader(string? Policy, Guid DatabaseId, Guid ServerUuid, string? Database,
        uint Port, string? Modules, long PreviousWriterGeneration, long WriterGeneration, CandidateHeader? Review);

    private sealed record CandidateHeader(string? HostAssemblySha256, string? PvfSha256);

    internal static async Task VerifyFirstWriterAsync(MySqlConnection db, MySqlTransaction transaction,
        MySqlConnectionFactory factory, MySqlStorageState state, MySqlFirstWriterProof? expected, CancellationToken token,IReadOnlySet<string>? preGuildTables=null)
    {
        if (state.WriterGeneration != 1 || state.WriterConnection is not null)
        {
            if (expected is not null)
                throw new InvalidOperationException("The reviewed activation receipt is for the first writer only.");
            return;
        }

        using var query = new MySqlCommand("""
            SELECT ordinal,`key`,`value` FROM foundation_state WHERE key_hash=@hash ORDER BY ordinal FOR SHARE
            """, db, transaction);
        query.Parameters.AddWithValue("@hash", MarkerHash);
        byte[] marker;
        await using (var rows = await query.ExecuteReaderAsync(token))
        {
            if (!await rows.ReadAsync(token) || rows.GetInt64(0) != 1 ||
                !rows.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(MarkerKey) ||
                rows.GetBytes(2, 0, null, 0, 0) is <= 0 or > 65_536)
                throw new InvalidDataException("The activated MySQL target has no valid first-writer marker.");
            marker = rows.GetFieldValue<byte[]>(2);
            if (await rows.ReadAsync(token))
                throw new InvalidDataException("The activated MySQL target has more than one first-writer marker.");
        }

        ActivationMarkerHeader? header;
        try { header = JsonSerializer.Deserialize<ActivationMarkerHeader>(marker, BackupJson); }
        catch (JsonException error) { throw new InvalidDataException("The MySQL first-writer marker is malformed.", error); }
        if (header is null || header.DatabaseId != state.DatabaseId || header.Modules != state.Modules ||
            header.ServerUuid != factory.ServerUuid || header.Port != factory.Port || header.Database != factory.Database ||
            header.PreviousWriterGeneration != 0 || header.WriterGeneration != state.WriterGeneration)
            throw new InvalidDataException("The MySQL first-writer marker belongs to a different target.");
        if (header.Policy == MarkerPolicy && header.Review is null && expected is null)
            return;
        if (header.Policy == FreshCloudPolicy && header.Review is null && expected is null)
        {
            await MySqlReleaseInitialization.VerifyPristineAsync(db, transaction,
                MySqlReleaseInitialization.CreateMarker(state.DatabaseId), 2, token,preGuildTables);
            return;
        }
        if (header.Policy != ReviewedMarkerPolicy || header.Review is null)
            throw new InvalidDataException("The MySQL first-writer marker has no matching activation policy.");
        if (expected is null)
            throw new InvalidOperationException("The first MySQL writer requires the reviewed activation receipt.");
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(marker), ParseSha256(expected.MarkerSha256, "activation marker")) ||
            !string.Equals(header.Review.HostAssemblySha256, expected.HostAssemblySha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(header.Review.PvfSha256, expected.PvfSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The running Host or PVF differs from the reviewed activation marker.");
    }

    private static byte[] ParseSha256(string? value, string description)
    {
        if (value?.Length == 64)
            try { return Convert.FromHexString(value); }
            catch (FormatException) { }
        throw new InvalidDataException($"A valid SHA-256 digest is required for the {description}.");
    }

    private static void RequireRegularPath(string path, bool directoryExpected)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            ((attributes & FileAttributes.Directory) != 0) != directoryExpected)
            throw new InvalidDataException("The reviewed MySQL backup must use regular files in a regular directory.");
    }

    private static FileStream OpenBackupFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        RequireRegularPath(path, directoryExpected: false);
        return new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static async Task<string> VerifyImportLedgerAsync(MySqlConnection db, MySqlTransaction transaction,
        string modules, byte[] sourceSha, bool verifyLiveCounts, CancellationToken token)
    {
        var tables = modules.Split(',').SelectMany(MySqlSchemaDefinition.ForModule)
            .Where(table => table.Name != MySqlSchemaMigrations.ReceiptGenerationTable)
            .Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        byte[]? migrationId = null;
        long batch = 0;
        string? lastTable = null;
        using var read = new MySqlCommand("""
            SELECT batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count
            FROM s9a1_import_ledger ORDER BY batch_no
            """, db, transaction);
        await using (var rows = await read.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                byte[] rowMigrationId = rows.GetFieldValue<byte[]>(1);
                string table = Encoding.ASCII.GetString(rows.GetFieldValue<byte[]>(3));
                long count = rows.GetInt64(5);
                bool previous = counts.TryGetValue(table, out long prior);
                if (rows.GetInt64(0) != batch++ || !tables.Contains(table) || count < 0 || prior > long.MaxValue - count ||
                    previous && (table != lastTable || count == 0 || prior == 0) ||
                    !rows.GetFieldValue<byte[]>(2).AsSpan().SequenceEqual(sourceSha) ||
                    rows.GetFieldValue<byte[]>(4).AsSpan().IndexOfAnyExcept((byte)0) < 0 ||
                    (migrationId is null ? rowMigrationId.AsSpan().IndexOfAnyExcept((byte)0) < 0
                        : !rowMigrationId.AsSpan().SequenceEqual(migrationId)))
                    throw new InvalidDataException("The import ledger is inconsistent with the sealed source or batch sequence.");
                counts[table] = prior + count;
                lastTable = table;
                migrationId ??= rowMigrationId;
            }
        }
        if (migrationId is null || counts.Count != tables.Count)
            throw new InvalidDataException("The import ledger does not cover every table in the validated module manifest.");

        if (verifyLiveCounts)
        {
            foreach (string table in tables)
            {
                using var count = new MySqlCommand($"SELECT COUNT(*) FROM `{table}`", db, transaction);
                if (Convert.ToInt64(await count.ExecuteScalarAsync(token)) != counts[table])
                    throw new InvalidDataException($"The import ledger row count differs from the validated target table {table}.");
            }
        }
        return Convert.ToHexString(migrationId);
    }

    private static async Task InsertMarkerAsync(MySqlConnection db, MySqlTransaction transaction, byte[] marker,
        CancellationToken token)
    {
        using var command = new MySqlCommand("""
            INSERT INTO foundation_key_buckets(key_hash) VALUES(@hash);
            INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(@hash,1,@key,@marker);
            """, db, transaction);
        AddMarkerParameters(command, marker);
        try { await command.ExecuteNonQueryAsync(token); }
        catch (MySqlException error) when (error.Number == 1062)
        {
            throw new InvalidDataException("The activation marker already exists on a target with a closed writer gate.", error);
        }
    }

    private static async Task VerifyMarkerAsync(MySqlConnection db, MySqlTransaction transaction, byte[] marker,
        CancellationToken token)
    {
        using var command = new MySqlCommand("""
            SELECT (SELECT COUNT(*) FROM foundation_state WHERE key_hash=@hash)=1 AND
                EXISTS(SELECT 1 FROM foundation_state WHERE key_hash=@hash AND ordinal=1 AND `key`=@key AND `value`=@marker)
            """, db, transaction);
        AddMarkerParameters(command, marker);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 1)
            throw new InvalidDataException("The durable activation marker differs from the reviewed evidence.");
    }

    private static void AddMarkerParameters(MySqlCommand command, byte[] marker)
    {
        command.Parameters.AddWithValue("@hash", MarkerHash);
        command.Parameters.AddWithValue("@key", MarkerKey);
        command.Parameters.AddWithValue("@marker", marker);
    }

    private static async Task OpenAdmissionAsync(MySqlConnection db, MySqlTransaction transaction, MySqlStorageState state,
        long nextGeneration, CancellationToken token)
    {
        using var command = new MySqlCommand("""
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=@next
            WHERE singleton=1 AND database_id=@id AND modules=@modules AND phase='Validated'
                AND writer_generation=@previous AND writer_connection IS NULL AND write_admission_opened=0
            """, db, transaction);
        command.Parameters.AddWithValue("@next", nextGeneration);
        command.Parameters.AddWithValue("@id", state.DatabaseId.ToByteArray());
        command.Parameters.AddWithValue("@modules", state.Modules);
        command.Parameters.AddWithValue("@previous", state.WriterGeneration);
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The validated target changed before activation.");
    }
}
