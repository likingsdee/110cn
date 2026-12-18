using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;
using Serve100.Tests;

internal static class RestoredRowsVerificationTests
{
    private const string Manifest = "foundation,local-entry";

    internal static async Task EvidenceAsync()
    {
        Check(NativeCanonicalRedump.ParseAuthOnly("# comment\r\n[client]\r\n user = \"reviewer\" \r\n password = \"x#y=z\"\r\n", "reviewer") ==
            "[client]\nuser=reviewer\npassword=\"x#y=z\"\n", "Native auth options changed the reviewed credentials");
        foreach (string unsafeOption in new[] { "host=example", "!include other.cnf", "[mysqldump]", "user=reviewer", "password=second" })
            await RejectAsync(() => Task.FromResult(NativeCanonicalRedump.ParseAuthOnly(
                "[client]\nuser=reviewer\npassword=first\n" + unsafeOption, "reviewer")), "option file");
        await RejectAsync(() => Task.FromResult(NativeCanonicalRedump.ParseAuthOnly(
            "[client]\nuser=other\npassword=first\n", "reviewer")), "reviewed user");

        Guid id = Guid.NewGuid();
        var origin = new BatchDatabaseIdentity(Guid.NewGuid(), 14419, "original_schema", id);
        var target = new BatchDatabaseIdentity(Guid.NewGuid(), 14429, "s9a1_test_" + Guid.NewGuid().ToString("N"), id);
        using var files = new EvidenceFiles(origin, target);
        var evidence = await files.ReadAsync();
        Check(evidence.Origin == origin && evidence.Target == target && evidence.Modules == Manifest &&
            evidence.BackupManifestSha256 == files.ManifestSha && evidence.BackupSha256 == files.PayloadSha &&
            evidence.StandaloneProofSha256 == files.ProofSha, "Reviewed recovery evidence changed identity");

        await RejectAsync(() => files.ReadAsync(proofSha: new string('A', 64)), "reviewed SHA-256");
        files.WriteProof(new { files.Proof.Format, Unknown = true });
        await RejectAsync(() => files.ReadAsync(), "malformed");
        files.WriteProof(files.Proof with { SourceDatabase = "unrelated" });
        await RejectAsync(() => files.ReadAsync(), "standalone restore proof");
        files.WriteProof(files.Proof with { TargetDatabase = origin.Database, TargetServerUuid = origin.ServerUuid, TargetPort = origin.Port });
        await RejectAsync(() => files.ReadAsync(), "standalone restore proof");
        files.WriteProof(files.Proof with { RestoredSha256 = new string('B', 64) });
        await RejectAsync(() => files.ReadAsync(), "standalone restore proof");
        files.WriteProof(files.Proof);
        File.WriteAllBytes(files.Payload, [0x43, 0x41, 0x42]);
        await RejectAsync(() => files.ReadAsync(), "backup payload");
    }

    internal static async Task VerifyAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        using var source = await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(31, marked: true);
        string originalSha = Hash(source.Source);
        var upgrade = await SourceWorkCopyUpgrade.UpgradeAsync(source.Source, originalSha, source.Destination, token);
        string normalizedSha = upgrade.Plan.SourceSha256;
        await using var origin = await MySqlTestDatabase.CreateAsync(token);
        await using var restored = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(origin.Factory, Manifest.Split(','), token);
        await MySqlSchemaMigrations.PrepareAsync(restored.Factory, Manifest.Split(','), token);
        var imported = await SnapshotBatchImport.ImportAsync(source.Destination, normalizedSha, originalSha, origin.Factory,
            state.DatabaseId, token, source.Source);
        var liveProof = await SnapshotBatchImport.VerifyAsync(source.Destination, normalizedSha, originalSha, origin.Factory,
            state.DatabaseId, token, source.Source);

        await using var db = await restored.Factory.OpenAsync(token);
        using (var seed = new MySqlCommand("UPDATE s9a1_storage_state SET database_id=@id", db))
        {
            seed.Parameters.AddWithValue("@id", state.DatabaseId.ToByteArray());
            await seed.ExecuteNonQueryAsync(token);
        }
        var clonedImport = await SnapshotBatchImport.ImportAsync(source.Destination, normalizedSha, originalSha, restored.Factory,
            state.DatabaseId, token, source.Source);
        Check(clonedImport.MigrationId != imported.MigrationId, "Fixture clone did not have a distinct migration ID");

        using var files = new EvidenceFiles(BatchDatabaseIdentity.FromFactory(origin.Factory, state.DatabaseId),
            BatchDatabaseIdentity.FromFactory(restored.Factory, state.DatabaseId));
        var evidence = await files.ReadAsync();
        await RejectAsync(() => Verify(evidence, restored.Factory), "sealed source batch");
        await RejectAsync(() => Verify(evidence, origin.Factory), "restore target");
        await Sql($"""
            DELETE FROM s9a1_import_ledger;
            INSERT INTO s9a1_import_ledger SELECT * FROM `{origin.Schema}`.s9a1_import_ledger;
            CREATE TRIGGER forbid_restored_verify_state BEFORE UPDATE ON s9a1_storage_state
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='restored verification wrote state';
            """);

        var report = await Verify(evidence, restored.Factory);
        Check(report.Format == "S9A1-RestoredRowsVerification/v1" && report.Outcome == "RestoredRowsVerified" &&
            report.Origin == evidence.Origin && report.Target == evidence.Target && report.MigrationId == imported.MigrationId &&
            report.LedgerSha256 == liveProof.LedgerSha256 && report.Batches == liveProof.Batches &&
            report.Lineage == "ReproducedUpgrade" && report.OriginalSha256 == originalSha && report.NormalizedSha256 == normalizedSha,
            "The restored exact proof differs from the origin-bound import");
        Check(await Verify(evidence, restored.Factory) == report, "Restored proof is not deterministic");
        await Sql("INSERT INTO local_raid_completions VALUES(REPEAT('a',32),0,'{}')");
        await RejectAsync(() => Verify(evidence, restored.Factory), "row count");
        await Sql("DELETE FROM local_raid_completions");
        Check(await Verify(evidence, restored.Factory) == report, "Empty raid ledger restoration changed the origin-bound proof");

        await Sql("SET SESSION innodb_lock_wait_timeout=1");
        using (var empty = new MySqlCommand("SELECT COUNT(*) FROM foundation_key_buckets", db))
            Check(Convert.ToInt64(await empty.ExecuteScalarAsync(token)) == 0, "The insertion fence fixture must begin empty");
        var fenced = await VerifySnapshot(async (held, ct) =>
        {
            using var owner = new MySqlCommand("SELECT IS_USED_LOCK(@name)", db);
            owner.Parameters.AddWithValue("@name", held.LockName);
            Check(Convert.ToUInt64(await owner.ExecuteScalarAsync(ct)) == held.LockOwner && held.Account.Length > 0,
                "The redump did not receive the exact maintenance owner");
            owner.CommandText = "SELECT GET_LOCK(@name,0)";
            Check(Convert.ToInt64(await owner.ExecuteScalarAsync(ct)) == 0, "A competing process acquired the redump lock");
            await RejectWriteAsync("UPDATE local_entry_characters SET revision=98 WHERE id=7");
            await RejectWriteAsync("INSERT INTO foundation_key_buckets (key_hash) VALUES (UNHEX(SHA2('empty-gap',256)))");
            await RejectWriteAsync("INSERT INTO local_raid_completions VALUES(REPEAT('b',32),0,'{}')");
            return new(3, files.PayloadSha);
        });
        Check(fenced.Format == "S9A1-RestoredSnapshotVerification/v1" && fenced.Outcome == "RestoredSnapshotVerified" &&
            fenced.Rows == report && fenced.ComparisonProfile == "mysqldump-primary-key/v1" &&
            fenced.CanonicalSha256 == files.PayloadSha && fenced.CanonicalBytes == 3,
            "Combined proof did not bind the verified rows and canonical snapshot");
        await RejectAsync(() => VerifySnapshot((_, _) => Task.FromResult(new CanonicalRedumpResult(3, new string('F', 64)))),
            "canonical redump differs");
        await RejectAsync(() => VerifySnapshot((_, _) => Task.FromResult(new CanonicalRedumpResult(4, files.PayloadSha))),
            "canonical redump differs");

        await Sql("UPDATE local_entry_characters SET revision=99 WHERE id=7");
        await RejectAsync(() => Verify(evidence, restored.Factory), "readback");
        await RejectAsync(() => VerifySnapshot((_, _) => throw new InvalidOperationException("Drift must stop before redump")),
            "readback");
        Check(Hash(source.Source) == originalSha && Hash(source.Destination) == normalizedSha, "Verification changed a SQLite seal");

        Task<RestoredRowsVerificationReport> Verify(ReviewedRestoreEvidence recovery, MySqlConnectionFactory factory) =>
            SnapshotBatchImport.VerifyRestoredRowsAsync(recovery, source.Destination, normalizedSha, originalSha,
                factory, state.DatabaseId, token, source.Source);

        Task<RestoredSnapshotVerificationReport> VerifySnapshot(
            Func<HeldVerificationConnection, CancellationToken, Task<CanonicalRedumpResult>> redump) =>
            SnapshotBatchImport.VerifyRestoredSnapshotAsync(evidence, source.Destination, normalizedSha, originalSha,
                restored.Factory, state.DatabaseId, redump, token, source.Source);

        async Task RejectWriteAsync(string sql)
        {
            try { await Sql(sql); }
            catch (MySqlException error) when (error.Number == 1205) { return; }
            throw new InvalidOperationException("The canonical verification allowed a competing write");
        }

        async Task Sql(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(token);
        }
    }

    private static async Task RejectAsync<T>(Func<Task<T>> run, string reason)
    {
        try { await run(); }
        catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected rejection containing {reason}");
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record ProofRecord(string Format, string Outcome, string Verification, string RecoveryMode, string ComparisonProfile,
        Guid SourceServerUuid, uint SourcePort, string SourceDatabase, Guid TargetServerUuid, uint TargetPort, string TargetDatabase,
        Guid DatabaseId, string Modules, string Phase, long WriterGeneration, bool WriteAdmissionOpened,
        string ManifestSha256, string BackupSha256, long Bytes, string RestoredSha256, DateTimeOffset VerifiedUtc);

    private sealed class EvidenceFiles : IDisposable
    {
        private readonly string directory = Path.Combine(ProtectedSqliteWorkspace.Root, "restore-evidence-" + Guid.NewGuid().ToString("N"));
        private string ManifestPath => Path.Combine(directory, "manifest.json");
        private string ProofPath => Path.Combine(directory, "standalone-proof.json");
        internal string Payload => Path.Combine(directory, "backup.sql");
        internal string ManifestSha => Hash(ManifestPath);
        internal string ProofSha => Hash(ProofPath);
        internal string PayloadSha { get; }
        internal ProofRecord Proof { get; }

        internal EvidenceFiles(BatchDatabaseIdentity origin, BatchDatabaseIdentity target)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Payload, [0x41, 0x41, 0x42]);
            PayloadSha = Hash(Payload);
            var timestamp = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            File.WriteAllBytes(ManifestPath, JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = "S9A1-MySqlBackup/v1", RecoveryMode = "FullSnapshot", ComparisonProfile = "mysqldump-primary-key/v1",
                origin.DatabaseId, origin.ServerUuid, ServerVersion = "8.4.13", origin.Port, origin.Database, Modules = Manifest,
                Phase = "Validated", WriterGeneration = 0L, StartedUtc = timestamp, FinishedUtc = timestamp,
                Payload = "backup.sql", Bytes = 3L, Sha256 = PayloadSha
            }));
            Proof = new("S9A1-MySqlStandaloneRestoreProof/v1", "Verified", "ReviewedSnapshotAndCanonicalRedump", "FullSnapshot",
                "mysqldump-primary-key/v1", origin.ServerUuid, origin.Port, origin.Database, target.ServerUuid, target.Port,
                target.Database, origin.DatabaseId, Manifest, "Validated", 0, false, ManifestSha, PayloadSha, 3, PayloadSha, timestamp);
            WriteProof(Proof);
        }

        internal void WriteProof<T>(T proof) => File.WriteAllBytes(ProofPath, JsonSerializer.SerializeToUtf8Bytes(proof));

        internal Task<ReviewedRestoreEvidence> ReadAsync(string? proofSha = null) =>
            ReviewedRestoreEvidence.ReadAsync(directory, ManifestSha, ProofPath, proofSha ?? ProofSha, default);

        public void Dispose()
        {
            File.Delete(ProofPath);
            File.Delete(ManifestPath);
            File.Delete(Payload);
            Directory.Delete(directory);
        }
    }
}
