using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlStorageActivationTests
{
    private const string LocalModules = "foundation,local-entry";
    private const string ActivationKey = "storage-activation/mysql-v1";
    private static readonly string SealedSource = new('A', 64);
    private static readonly string MigrationId = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL activation opens a fresh target atomically and replays only before the first writer", FreshAndReplay);
        yield return ("MySQL activation refuses altered backup evidence and a mismatched or unvalidated target", RefuseBackupAndTarget);
        yield return ("MySQL activation verifies complete split import batches and exact sealed-source provenance", ImportedProvenance);
        yield return ("MySQL imported receipts activate without adding derived generation seals to the signed ledger", ImportedReceiptSeals);
        yield return ("MySQL activation refuses stale generations lock contention and cancellation without writing", RefuseStaleAndHeld);
        yield return ("MySQL activation rolls back the durable receipt when opening the gate fails", Rollback);
        yield return ("Reviewed MySQL activation fences exact data and requires the reviewed first Host", ReviewedCutover);
    }

    private static async Task FreshAndReplay()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await Fresh(fixture, token);
        var backup = await Backup(fixture, state, token);
        await Check.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var invalid = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, token);
        });

        var activation = await Activate(fixture, state, backup, token);
        Check.Equal(state.DatabaseId, activation.DatabaseId);
        Check.Equal(LocalModules, activation.Modules);
        Check.Equal(1L, activation.WriterGeneration);
        Check.Equal(backup.ManifestSha256, activation.ManifestSha256);
        Check.Equal(backup.PayloadSha256, activation.BackupSha256);
        Check.Equal<string?>(null, activation.SourceSha256);
        Check.Equal<string?>(null, activation.MigrationId);
        Check.True(!activation.Replayed);
        await using var db = await fixture.Factory.OpenAsync(token);
        Check.Equal(state with { Phase = MySqlStoragePhase.Active, WriterGeneration = 1, WriteAdmissionOpened = true },
            await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        using var receipt = JsonDocument.Parse((byte[])(await Scalar(db,
            $"SELECT value FROM foundation_state WHERE `key`='{ActivationKey}'", token))!);
        var payload = receipt.RootElement;
        Check.Equal(state.DatabaseId, payload.GetProperty("DatabaseId").GetGuid());
        Check.Equal(backup.ManifestSha256, payload.GetProperty("ManifestSha256").GetString());
        Check.Equal(0L, payload.GetProperty("PreviousWriterGeneration").GetInt64());
        Check.Equal(1L, payload.GetProperty("WriterGeneration").GetInt64());

        await Execute(db, """
            CREATE TRIGGER forbid_activation_replay BEFORE UPDATE ON s9a1_storage_state FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='activation replay wrote state'
            """, token);
        Check.Equal(activation with { Replayed = true }, await Activate(fixture, state, backup, token));
        var otherBackup = await Backup(fixture, state, token, payload: "-- other reviewed backup");
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, otherBackup, token));
        await Execute(db, "DROP TRIGGER forbid_activation_replay", token);

        await using (var writer = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, token, LocalModules))
        {
            Check.Equal(2L, writer.Generation);
            await Check.ThrowsAsync<InvalidOperationException>(() => Activate(fixture, state, backup, token));
        }
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token));
        Check.Equal(1L, await ReceiptCount(db, token));
        Check.Equal(1_000_000L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
    }

    private static async Task RefuseBackupAndTarget()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        var validated = prepared with { Phase = MySqlStoragePhase.Validated };
        var backup = await Backup(fixture, validated, token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, prepared, backup, token));
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);

        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated, backup with { ManifestSha256 = new string('C', 64) }, token));
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated with { DatabaseId = Guid.NewGuid() }, backup, token));
        var wrongPort = await Backup(fixture, validated, token, portOffset: 1);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated, wrongPort, token));
        var activeBackup = await Backup(fixture, validated with { Phase = MySqlStoragePhase.Active }, token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated, activeBackup, token));

        await File.WriteAllTextAsync(Path.Combine(backup.Path, "backup.sql"), "-- Synthetic activation backup", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated, backup, token));
        var cleanBackup = await Backup(fixture, validated, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, "UPDATE local_entry_accounts SET cera=999999 WHERE account='local'", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, validated, cleanBackup, token));
        Check.Equal(validated, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(0L, await ReceiptCount(db, token));
    }

    private static async Task ImportedProvenance()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "counter"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            INSERT INTO foundation_key_buckets VALUES(UNHEX(SHA2('first',256))),(UNHEX(SHA2('second',256)));
            INSERT INTO foundation_state(key_hash,ordinal,`key`,value)
                VALUES(UNHEX(SHA2('first',256)),1,'first','source-value');
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """, token);
        var state = prepared with { Phase = MySqlStoragePhase.Validated };
        var backup = await Backup(fixture, state, token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token));
        await InsertLedger(db, 0, "foundation_key_buckets", 1, token);
        await InsertLedger(db, 1, "foundation_key_buckets", 1, token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token, SealedSource));
        await InsertLedger(db, 2, "foundation_state", 0, token);
        await InsertLedger(db, 3, "test_counter_state", 0, token);
        await InsertLedger(db, 4, "test_counter_commits", 0, token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token, SealedSource));
        await Execute(db, "UPDATE s9a1_import_ledger SET row_count=1 WHERE batch_no=2", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token, new string('D', 64)));
        await Execute(db, "UPDATE s9a1_import_ledger SET migration_id=UNHEX(REPEAT('ee',32)) WHERE batch_no=2", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token, SealedSource));
        await Execute(db, $"UPDATE s9a1_import_ledger SET migration_id=UNHEX('{MigrationId}') WHERE batch_no=2", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token));
        Check.Equal(state, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(0L, await ReceiptCount(db, token));

        var result = await Activate(fixture, state, backup, token, SealedSource.ToLowerInvariant());
        Check.Equal(SealedSource, result.SourceSha256);
        Check.Equal(MigrationId, result.MigrationId);
        Check.Equal(5L, await Number(db, "SELECT COUNT(*) FROM s9a1_import_ledger", token));
        Check.Equal(1L, await ReceiptCount(db, token));
        Check.Equal(result with { Replayed = true }, await Activate(fixture, state, backup, token, SealedSource));
    }

    private static async Task ImportedReceiptSeals()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES(1,'local',0,'Receipt','receipt',0,1,1,9,'{"Values":{}}',REPEAT('A',64),38,1,450,234,5,0,100);
            INSERT INTO local_character_receipts(character_id) VALUES(1);
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1;
            """, token);
        byte[] seal = (byte[])(await Scalar(db, "SELECT receipt_generation FROM local_character_receipt_generations WHERE character_id=1", token))!;
        int batch = 0;
        foreach (var table in LocalModules.Split(',').SelectMany(MySqlSchemaDefinition.ForModule)
            .Where(table => table.Name != MySqlSchemaMigrations.ReceiptGenerationTable))
        {
            int rows = checked((int)await Number(db, $"SELECT COUNT(*) FROM `{table.Name}`", token));
            await InsertLedger(db, batch++, table.Name, rows, token);
        }
        var state = prepared with { Phase = MySqlStoragePhase.Validated };
        var backup = await Backup(fixture, state, token);
        var activation = await Activate(fixture, state, backup, token, SealedSource);
        Check.Equal(SealedSource, activation.SourceSha256);
        Check.Equal(MigrationId, activation.MigrationId);
        Check.Equal(0L, await Number(db, "SELECT COUNT(*) FROM s9a1_import_ledger WHERE table_name='local_character_receipt_generations'", token));
        Check.Bytes(seal, (byte[])(await Scalar(db, "SELECT receipt_generation FROM local_character_receipt_generations WHERE character_id=1", token))!);
    }

    private static async Task RefuseStaleAndHeld()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await Fresh(fixture, token);
        var backup = await Backup(fixture, state, token);
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(() => Activate(fixture, state, backup, canceled.Token));
        }
        await using (var holder = await fixture.Factory.OpenAsync(token, dedicated: true))
        {
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(holder, MySqlSchemaMigrations.LockName(fixture.Factory), token);
            await Check.ThrowsAsync<InvalidOperationException>(() => Activate(fixture, state, backup, token));
            Check.Equal(0L, await ReceiptCount(holder, token));
        }

        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, "UPDATE s9a1_storage_state SET writer_generation=1 WHERE singleton=1", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Activate(fixture, state, backup, token));
        Check.Equal(state with { WriterGeneration = 1 }, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(0L, await ReceiptCount(db, token));
    }

    private static async Task Rollback()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await Fresh(fixture, token);
        var backup = await Backup(fixture, state, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            CREATE TRIGGER fail_activation BEFORE UPDATE ON s9a1_storage_state FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic activation fault'
            """, token);
        await Check.ThrowsAsync<MySqlException>(() => Activate(fixture, state, backup, token));
        Check.Equal(state, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(0L, await ReceiptCount(db, token));
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM foundation_key_buckets", token));
        await Execute(db, "DROP TRIGGER fail_activation", token);
        Check.True(!(await Activate(fixture, state, backup, token)).Replayed);
    }

    private static async Task ReviewedCutover()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], token);
        var validated = prepared with { Phase = MySqlStoragePhase.Validated };
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            INSERT INTO foundation_key_buckets VALUES(UNHEX(SHA2('first',256)));
            INSERT INTO foundation_state(key_hash,ordinal,`key`,value) VALUES(UNHEX(SHA2('first',256)),1,'first','reviewed');
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """, token);
        await InsertLedger(db, 0, "foundation_key_buckets", 1, token);
        await InsertLedger(db, 1, "foundation_state", 1, token);
        var backup = await Backup(fixture, validated, token, deterministic: true);
        string hostSha256;
        using (var hostAssembly = File.OpenRead(MySqlHostStartupTests.HostAssemblyPath))
            hostSha256 = Convert.ToHexString(await SHA256.HashDataAsync(hostAssembly, token));
        var review = new MySqlReviewedActivationEvidence(new('1', 64), new('2', 64), SealedSource, MigrationId,
            new('3', 64), backup.PayloadSha256, new('4', 64), new('5', 64), new('6', 64), hostSha256, null);

        int exactReads = 0;
        bool testLock = false;
        Task<MySqlStorageActivationReport> Reviewed(MySqlReviewedActivationEvidence reviewed) =>
            MySqlStorageActivation.ActivateReviewedImportAsync(fixture.Factory, prepared.DatabaseId, "foundation",
                backup.Path, backup.ManifestSha256, reviewed, static (_, _) => Task.CompletedTask, VerifyExact, token);

        await Execute(db, "UPDATE foundation_state SET value='drifted' WHERE ordinal=1", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Reviewed(review));
        Check.Equal(validated, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(0L, await ReceiptCount(db, token));
        await Execute(db, "UPDATE foundation_state SET value='reviewed' WHERE ordinal=1", token);
        await Check.ThrowsAsync<InvalidDataException>(() => Reviewed(review with { RestoredBackupSha256 = new('8', 64) }));
        Check.Equal(1, exactReads);

        testLock = true;
        var result = await Reviewed(review);
        Check.True(result.ActivationMarkerSha256?.Length == 64 && !result.Replayed);
        Check.Equal(result with { Replayed = true }, await Reviewed(review));
        Check.Equal(2, exactReads);
        await Check.ThrowsAsync<InvalidDataException>(() => Reviewed(review with { CandidateManifestSha256 = new('9', 64) }));
        Check.Equal(1L, await ReceiptCount(db, token));
        await Check.ThrowsAsync<InvalidOperationException>(() => MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, token));
        var proof = new MySqlFirstWriterProof(result.ActivationMarkerSha256!, review.HostAssemblySha256, null);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId,
            token, expectedGeneration: 1, firstWriter: proof with { MarkerSha256 = new('C', 64) }));
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId,
            token, expectedGeneration: 1, firstWriter: proof with { HostAssemblySha256 = new('C', 64) }));
        Check.Equal(1L, (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!.WriterGeneration);
        await MySqlHostStartupTests.StartReviewedAsync(fixture, prepared.DatabaseId, result.ActivationMarkerSha256!, token);
        Check.Equal(2L, (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!.WriterGeneration);
        await Check.ThrowsAsync<InvalidDataException>(() => Reviewed(review));

        async Task<MySqlActivationReadback> VerifyExact(MySqlConnection connection, MySqlTransaction transaction, CancellationToken ct)
        {
            exactReads++;
            using var read = new MySqlCommand("""
                SELECT value FROM foundation_state WHERE key_hash=UNHEX(SHA2('first',256)) AND ordinal=1
                """, connection, transaction);
            if (await read.ExecuteScalarAsync(ct) is not byte[] bytes || !bytes.AsSpan().SequenceEqual("reviewed"u8))
                throw new InvalidDataException("Live source bytes differ.");
            if (testLock)
            {
                await Execute(db, "SET SESSION innodb_lock_wait_timeout=1", ct);
                try
                {
                    await Execute(db, "UPDATE foundation_state SET value='intrusion' WHERE key_hash=UNHEX(SHA2('first',256)) AND ordinal=1", ct);
                    throw new InvalidOperationException("A direct writer replaced a fact read by activation.");
                }
                catch (MySqlException error) when (error.Number == 1205) { }
            }
            return new(MigrationId, review.LedgerSha256);
        }
    }

    private sealed record BackupEvidence(string Path, string ManifestSha256, string PayloadSha256);

    private static async Task<BackupEvidence> Backup(MySqlTestDatabase fixture, MySqlStorageState state, CancellationToken token,
        string payload = "-- synthetic activation backup", int portOffset = 0, bool deterministic = false)
    {
        await using var db = await fixture.Factory.OpenAsync(token);
        long port = await Number(db, "SELECT @@port", token);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = "S9A1-MySqlBackup/v1", RecoveryMode = "FullSnapshot", state.DatabaseId,
            fixture.Factory.ServerUuid, ServerVersion = "8.4.13", Port = port + portOffset,
            Database = fixture.Schema, state.Modules, Phase = state.Phase.ToString(), state.WriterGeneration,
            ComparisonProfile = deterministic ? "mysqldump-primary-key/v1" : null,
            StartedUtc = "2026-11-11T00:00:00.0000000+00:00", FinishedUtc = "2026-11-11T00:00:01.0000000+00:00",
            Payload = "backup.sql", Bytes = bytes.Length, Sha256 = digest
        });
        string directory = Path.Combine(Program.Work, "mysql-activation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, "backup.sql"), bytes, token);
        await File.WriteAllBytesAsync(Path.Combine(directory, "manifest.json"), manifest, token);
        return new(directory, Convert.ToHexString(SHA256.HashData(manifest)), digest);
    }

    private static Task<MySqlStorageActivationReport> Activate(MySqlTestDatabase fixture, MySqlStorageState state,
        BackupEvidence backup, CancellationToken token, string? source = null) =>
        MySqlStorageActivation.ActivateAsync(fixture.Factory, state.DatabaseId, state.Modules,
            backup.Path, backup.ManifestSha256, source, token);

    private static async Task<MySqlStorageState> Fresh(MySqlTestDatabase fixture, CancellationToken token)
    {
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, state.DatabaseId, token);
        return state with { Phase = MySqlStoragePhase.Validated };
    }

    private static Task InsertLedger(MySqlConnection db, int batch, string table, int rows, CancellationToken token) =>
        Execute(db, $"""
            INSERT INTO s9a1_import_ledger VALUES({batch},UNHEX('{MigrationId}'),UNHEX('{SealedSource}'),'{table}',UNHEX(REPEAT('01',32)),{rows})
            """, token);

    private static async Task Execute(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = new MySqlCommand(sql, db);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<object?> Scalar(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = new MySqlCommand(sql, db);
        return await command.ExecuteScalarAsync(token);
    }

    private static async Task<long> Number(MySqlConnection db, string sql, CancellationToken token) =>
        Convert.ToInt64(await Scalar(db, sql, token));

    private static Task<long> ReceiptCount(MySqlConnection db, CancellationToken token) =>
        Number(db, $"SELECT COUNT(*) FROM foundation_state WHERE `key`='{ActivationKey}'", token);
}
