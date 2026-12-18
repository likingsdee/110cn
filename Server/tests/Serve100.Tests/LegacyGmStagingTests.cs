using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LegacyGmStagingTests
{
    internal static async Task RejectsArguments()
    {
        using var output = new StringWriter();
        Check.Equal(4, await LegacyGmReconciliationCommand.RunAsync(["--stage-reviewed-legacy-gm"], output));
        using var report = JsonDocument.Parse(output.ToString());
        Check.Equal("Unsupported", report.RootElement.GetProperty("status").GetString());
        Check.Equal("None", report.RootElement.GetProperty("queuePublication").GetString());
        Check.Equal(4, await Host.Program.Main(["--stage-reviewed-legacy-gm"]));
    }

    internal static async Task StagesReviewedIntent()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Sql("""
            INSERT INTO local_entry_accounts(account,phase) VALUES ('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES (7,'local',0,'Fixture','fixture',0,1,0,9,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100);
            INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(7,X'7B7D');
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] migration = RandomNumberGenerator.GetBytes(32), normalized = Convert.FromHexString(new string('E', 64));
        await MySqlLegacyGmReconciliationTests.SeedLedgerAsync(db, state.Modules, migration, normalized, 1, splitRoles: false, token);
        var (ledger, rows, batches) = await MySqlLegacyGmReconciliationTests.FingerprintAsync(db, migration, normalized, token);
        string suffix = Guid.NewGuid().ToString("N");
        string root = Path.Combine(Program.Work, "reviewed-stage-" + suffix);
        Directory.CreateDirectory(Path.Combine(root, "config"));
        string frozen = Path.Combine(root, "one old intent.json"), proof = Path.Combine(root, "one proof.json");
        string pvfPath = GmItemCatalogTests.Write("stage-pvf-" + suffix);
        string changedPvf = GmItemCatalogTests.Write("stage-changed-" + suffix, "different");
        string pvfHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pvfPath)));
        string templateHash;
        using (var provider = new PvfResourceProvider(pvfPath))
        {
            var items = new LocalPvfItemTemplates(provider);
            items.PrepareGm(110);
            templateHash = items.GetGm(110)!.ResourceHash;
        }
        string keyVar = "S9A1_STAGE_KEY_" + suffix, connVar = "S9A1_STAGE_CONN_" + suffix;
        var (connection, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        string selected = new MySqlConnectionStringBuilder(connection) { Database = fixture.Schema }.ConnectionString;
        Environment.SetEnvironmentVariable(keyVar, Convert.ToHexString(key));
        Environment.SetEnvironmentVariable(connVar, selected);
        string queue = Path.Combine(root, "runtime", "gm-mail-outbox", state.DatabaseId.ToString("N"));
        var outbox = new LocalGmMailOutbox(root, state.DatabaseId);
        var pending = new LocalGmMailGrantCommand("local", 7, 110, 3, Guid.NewGuid(), "frozen pending");
        var binding = new LegacyGmReviewedBinding(state.DatabaseId, fixture.Factory.ServerUuid, fixture.Factory.Port,
            fixture.Schema, state.Modules, new('A', 64), Convert.ToHexString(normalized), pvfHash, null, templateHash, new('B', 64),
            new('C', 64), Convert.ToHexString(migration), ledger, rows, batches, LegacyGmClosedDisposition.Absent);
        string[] args = ["--stage-reviewed-legacy-gm", "--root", root, "--proof", proof, "--frozen", frozen, "--key-env", keyVar];
        try
        {
            await Configure(pvfPath, allow: true);
            var original = await WriteProof(pending, binding);
            await Expect([.. args, "--template-sha256", templateHash], 4, "Unsupported", "None");
            var v1 = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.MailOutbox, pending.OperationId,
                new(binding.DatabaseId, binding.OriginalSha256, pvfHash, null, templateHash), original.Raw, key);
            await File.WriteAllBytesAsync(proof, JsonSerializer.SerializeToUtf8Bytes(v1), token);
            await Expect(args, 4, "Unsupported", "None");
            await File.WriteAllBytesAsync(proof, original.ProofBytes, token);
            await Configure(changedPvf, allow: true);
            await Expect(args, 3, "Mismatch", "None");
            await Configure(pvfPath, allow: false);
            await Expect(args, 4, "Unsupported", "None");
            Check.True(!Directory.Exists(queue));

            await Configure(pvfPath, allow: true);
            await WriteProof(pending with { Count = 1001 }, binding);
            await Expect(args, 4, "Unsupported", "None");
            await File.WriteAllBytesAsync(frozen, original.Raw, token);
            await File.WriteAllBytesAsync(proof, original.ProofBytes, token);
            string lockName = MySqlSchemaMigrations.LockName(fixture.Factory);
            await using (var holder = await fixture.Factory.OpenAsync(token, dedicated: true))
            {
                await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(holder, lockName, token);
                await Expect(args, 5, "Unavailable", "None");
                Check.True(!Directory.Exists(queue));
            }
            await File.WriteAllBytesAsync(frozen, [.. original.Raw, (byte)' '], token);
            await Expect(args, 3, "Mismatch", "None");
            await File.WriteAllBytesAsync(frozen, original.Raw, token);
            Check.True(!Directory.Exists(queue));
            await Expect(args, 0, "Queued", "Confirmed");
            var queued = outbox.Read(pending.OperationId);
            Check.Equal(pending, queued?.Intent);
            Check.Equal(templateHash, queued?.ResourceHash);
            Check.Equal(state.DatabaseId, queued?.DatabaseId);
            string pendingPath = QueuePath(pending.OperationId);
            byte[] exactFile = await File.ReadAllBytesAsync(pendingPath, token);
            DateTime existingWrite = File.GetLastWriteTimeUtc(pendingPath);
            await Expect(args, 0, "Queued", "Confirmed");
            Check.Bytes(exactFile, await File.ReadAllBytesAsync(pendingPath, token));
            Check.Equal(existingWrite, File.GetLastWriteTimeUtc(pendingPath));
            Check.Bytes(original.Raw, await File.ReadAllBytesAsync(frozen, token));
            Check.Bytes(original.ProofBytes, await File.ReadAllBytesAsync(proof, token));

            var conflict = pending with { Reason = "conflicting proof" };
            await WriteProof(conflict, binding);
            await Expect(args, 3, "Mismatch", "None");
            Check.Bytes(exactFile, await File.ReadAllBytesAsync(pendingPath, token));
            outbox.Complete(pending, "Rejected", "fixture terminal");
            var terminal = await File.ReadAllBytesAsync(pendingPath, token);
            await WriteProof(pending, binding);
            await Expect(args, 3, "Mismatch", "None");
            Check.Bytes(terminal, await File.ReadAllBytesAsync(pendingPath, token));

            var committed = pending with { OperationId = Guid.NewGuid(), Reason = "committed" };
            await SetReceipt(committed);
            await WriteProof(committed, binding with { ClosedDisposition = LegacyGmClosedDisposition.Ready });
            await Expect(args, 0, "Ready", "None");
            Check.True(!File.Exists(QueuePath(committed.OperationId)));

            var uncertain = pending with { OperationId = Guid.NewGuid(), Reason = "disconnect once" };
            var toStage = await WriteProof(uncertain, binding);
            await Sql("SET SESSION innodb_lock_wait_timeout=1");
            var interrupted = await LegacyGmReceiptReconciler.StageReviewedAsync(fixture.Factory, state.DatabaseId, toStage.Proof,
                toStage.Raw, key, new LegacyGmQueueStage(
                    (_, _) => Task.FromResult(new LegacyGmStageResources(templateHash, pvfHash, true)),
                    async (intent, hash, ct) =>
                    {
                        using var owner = new MySqlCommand("SELECT IS_USED_LOCK(@lock)", db);
                        owner.Parameters.AddWithValue("@lock", lockName);
                        ulong thread = Convert.ToUInt64(await owner.ExecuteScalarAsync(ct));
                        Check.True(thread != 0);
                        owner.CommandText = "SELECT GET_LOCK(@lock,0)";
                        Check.Equal(0L, Convert.ToInt64(await owner.ExecuteScalarAsync(ct)));
                        try
                        {
                            await Sql("UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=1");
                            throw new InvalidOperationException("Queue publication did not fence a competing state update.");
                        }
                        catch (MySqlException error) { Check.Equal(1205, error.Number); }
                        var published = outbox.Enqueue(intent, hash);
                        await Sql("KILL CONNECTION " + thread.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        return published;
                    }), token);
            Check.Equal(LegacyGmReconciliationStatus.Unavailable, interrupted.Status);
            Check.Equal(LegacyGmQueuePublication.Unconfirmed, interrupted.QueuePublication);
            var kept = await File.ReadAllBytesAsync(QueuePath(uncertain.OperationId), token);
            await Expect(args, 0, "Queued", "Confirmed");
            Check.Bytes(kept, await File.ReadAllBytesAsync(QueuePath(uncertain.OperationId), token));
            using (var changed = new PvfResourceProvider(changedPvf))
            using (var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance,
                new LocalPvfItemTemplates(changed), state.DatabaseId))
                Check.Equal("Rejected", (await service.GrantMailAsync(uncertain, token)).Status);
            using (var service = new LocalGmOperatorService(root, new([]), NullLogger<LocalGmOperatorService>.Instance,
                databaseId: state.DatabaseId))
                Check.Equal("Forbidden", (await service.GrantMailAsync(uncertain, token)).Status);
            Check.Bytes(kept, await File.ReadAllBytesAsync(QueuePath(uncertain.OperationId), token));

            await SetMarker();
            await Sql("UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=1");
            var late = pending with { OperationId = Guid.NewGuid(), Reason = "active must not stage" };
            await WriteProof(late, binding);
            await Expect(args, 5, "Unavailable", "None");
            Check.True(!File.Exists(QueuePath(late.OperationId)));
            await WriteProof(committed, binding with { ClosedDisposition = LegacyGmClosedDisposition.Ready });
            await Expect(args, 0, "Ready", "None");
            Check.True(!File.Exists(QueuePath(committed.OperationId)));
            Check.True(!Directory.EnumerateFiles(queue, "*.tmp").Any());
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyVar, null);
            Environment.SetEnvironmentVariable(connVar, null);
            CryptographicOperations.ZeroMemory(key);
        }

        string QueuePath(Guid id) => Path.Combine(queue, id.ToString("N") + ".json");

        async Task Expect(string[] command, int code, string status, string publication)
        {
            using var output = new StringWriter();
            Check.Equal(code, await LegacyGmReconciliationCommand.RunAsync(command, output));
            using var json = JsonDocument.Parse(output.ToString());
            Check.Equal(status, json.RootElement.GetProperty("status").GetString());
            Check.Equal(publication, json.RootElement.GetProperty("queuePublication").GetString());
        }

        async Task<(byte[] Raw, LegacyGmReviewedProof Proof, byte[] ProofBytes)> WriteProof(LocalGmMailGrantCommand intent,
            LegacyGmReviewedBinding reviewed)
        {
            byte[] raw = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Intent = intent, State = "Queued", Created = DateTimeOffset.UtcNow, ResourceHash = templateHash, Result = (string?)null
            });
            var signed = MySqlLegacyGmReconciliationTests.SignReviewed(LegacyGmIntentKind.MailOutbox, intent.OperationId, reviewed, raw, key);
            byte[] proofBytes = JsonSerializer.SerializeToUtf8Bytes(signed);
            await File.WriteAllBytesAsync(frozen, raw, token);
            await File.WriteAllBytesAsync(proof, proofBytes, token);
            return (raw, signed, proofBytes);
        }

        Task Configure(string path, bool allow) => File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"),
            JsonSerializer.Serialize(new
            {
                Storage = new { Provider = "MySql", MySql = new
                {
                    Database = fixture.Schema, fixture.Factory.ServerUuid, state.DatabaseId,
                    MaintenanceConnectionStringEnvironmentVariable = connVar
                } },
                Resources = new { Pvf = path },
                Gameplay = new { LocalAccountEnabled = true, GmAccounts = allow ? new[] { "local" } : Array.Empty<string>() }
            }), token);

        async Task Sql(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task SetReceipt(LocalGmMailGrantCommand intent)
        {
            string receiptKey = $"gm-mail:{intent.OperationId:N}";
            string input = JsonSerializer.Serialize(new
            {
                Source = "LocalOperator", Version = "AuthorizedLocalGmMail/v1", intent.Account, intent.Character, intent.TemplateId,
                intent.Count, intent.OperationId, intent.Reason, ResourceHash = templateHash
            });
            string result = JsonSerializer.Serialize(new LocalGmMailAuditResult(LocalMailboxRules.StableId($"mail:7:{receiptKey}"),
                intent.TemplateId, intent.Count, templateHash));
            var receipt = new LocalRewardReceipt(receiptKey, input, result, 8);
            using var command = new MySqlCommand("UPDATE local_character_receipts SET receipts_json=@raw WHERE character_id=7", db);
            command.Parameters.AddWithValue("@raw", JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, LocalRewardReceipt> { [receiptKey] = receipt }));
            await command.ExecuteNonQueryAsync(token);
        }

        async Task SetMarker()
        {
            byte[] markerKey = "storage-activation/mysql-v1"u8.ToArray();
            string backup = new('4', 64);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = "storage-activation/mysql-v2", binding.DatabaseId, binding.ServerUuid, binding.Database, binding.Port, binding.Modules,
                PreviousWriterGeneration = 0L, WriterGeneration = 1L, ManifestSha256 = new string('5', 64), BackupSha256 = backup,
                SourceSha256 = binding.NormalizedSha256, binding.MigrationId,
                Review = new MySqlReviewedActivationEvidence(binding.ApprovalSha256, binding.OriginalSha256, binding.NormalizedSha256,
                    binding.MigrationId, binding.LedgerSha256, backup, new('6', 64), new('7', 64), new('8', 64), new('9', 64), pvfHash)
            });
            using var command = new MySqlCommand("""
                INSERT INTO foundation_key_buckets(key_hash) VALUES(@hash);
                INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(@hash,1,@key,@raw);
                """, db);
            command.Parameters.AddWithValue("@key", markerKey);
            command.Parameters.AddWithValue("@hash", SHA256.HashData(markerKey));
            command.Parameters.AddWithValue("@raw", bytes);
            await command.ExecuteNonQueryAsync(token);
        }
    }
}
