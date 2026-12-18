using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlLegacyGmReconciliationTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL reconciles authenticated frozen GM intents and exact imported receipts in a closed writer schema", Reconcile);
        yield return ("MySQL verifies v2 normalized GM provenance and never infers absence after admission", ReconcileReviewed);
    }

    private static async Task Reconcile()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var binding = new LegacyGmSourceBinding(state.DatabaseId, new('A', 64), new('B', 64), new('C', 64), new('D', 64));
        var operation = Guid.NewGuid();
        var intent = new LocalGmMailGrantCommand("local", 7, 110, 3, operation, "S9A1 GM 工作台物品发放");
        byte[] web = JsonSerializer.SerializeToUtf8Bytes(new
        {
            CharacterId = intent.Character, intent.TemplateId, intent.Count, RequestId = operation,
            SourceIdentity = binding.LegacyWebSourceIdentity
        });
        var webProof = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.WebRequest, operation, binding, web, key);
        string receiptKey = $"gm-mail:{operation:N}";
        long mailId = LocalMailboxRules.StableId($"mail:{intent.Character}:{receiptKey}");
        string input = JsonSerializer.Serialize(new
        {
            Source = "LocalOperator", Version = "AuthorizedLocalGmMail/v1", intent.Account, intent.Character,
            intent.TemplateId, intent.Count, intent.OperationId, intent.Reason, ResourceHash = binding.TemplateResourceHash
        });
        string result = JsonSerializer.Serialize(new LocalGmMailAuditResult(mailId, intent.TemplateId, intent.Count, binding.TemplateResourceHash));
        var receipt = new LocalRewardReceipt(receiptKey, input, result, 8);

        await using var db = await fixture.Factory.OpenAsync(token);
        using (var seed = db.CreateCommand())
        {
            seed.CommandText = """
                INSERT INTO local_entry_accounts(account,phase) VALUES ('local',5);
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                    stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
                    VALUES (7,'local',0,'Ab','ab',0,1,0,9,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100),
                           (8,'local',1,'Ac','ac',0,1,0,9,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100);
                INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(7,@receipt),(8,X'7B7D');
                UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
                """;
            seed.Parameters.Add("@receipt", MySqlDbType.LongBlob).Value = Encode(receipt);
            await seed.ExecuteNonQueryAsync(token);
        }

        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        byte[] migration = RandomNumberGenerator.GetBytes(32);
        byte[] source = Convert.FromHexString(binding.SourceDatabaseSha256);
        await SeedLedgerAsync(db, state.Modules, migration, source, 2, splitRoles: false, token);
        var ready = await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256);
        Expect(ready, LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        Check.Equal(operation, ready.OperationId);
        Check.Equal<long?>(mailId, ready.MailId);

        await SeedLedgerAsync(db, state.Modules, migration, source, 2, splitRoles: false, token, legacyReceipts: true);
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);

        await RestoreMultiBatchLedger();
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE s9a1_import_ledger SET migration_id=UNHEX(REPEAT('EE',32)) WHERE batch_no=0");
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await RestoreMultiBatchLedger();
        foreach (var (sql, status) in new (string, LegacyGmReconciliationStatus)[]
        {
            ("DELETE FROM s9a1_import_ledger ORDER BY batch_no DESC LIMIT 1", LegacyGmReconciliationStatus.Unavailable),
            ("UPDATE s9a1_import_ledger SET batch_no=batch_no+1 ORDER BY batch_no DESC LIMIT 1", LegacyGmReconciliationStatus.Mismatch),
            ("""
                INSERT INTO s9a1_import_ledger
                SELECT last_batch.batch_no+1,first_batch.migration_id,first_batch.source_sha256,
                    'local_entry_characters',first_batch.payload_sha256,1
                FROM (SELECT * FROM s9a1_import_ledger ORDER BY batch_no DESC LIMIT 1) AS last_batch
                CROSS JOIN (SELECT * FROM s9a1_import_ledger ORDER BY batch_no LIMIT 1) AS first_batch
                """, LegacyGmReconciliationStatus.Mismatch),
            ("UPDATE s9a1_import_ledger SET payload_sha256=UNHEX(REPEAT('00',32)) WHERE batch_no=0", LegacyGmReconciliationStatus.Mismatch),
            ("UPDATE s9a1_import_ledger SET source_sha256=UNHEX(REPEAT('EF',32))", LegacyGmReconciliationStatus.Mismatch),
            ("""
                UPDATE s9a1_import_ledger SET row_count=2 WHERE table_name='local_entry_characters' LIMIT 1;
                UPDATE s9a1_import_ledger SET row_count=2 WHERE table_name='local_character_receipts' LIMIT 1;
                """, LegacyGmReconciliationStatus.Mismatch)
        })
        {
            await ChangeLedger(sql);
            Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
                status, LegacyGmResourceMatch.Match);
            await RestoreMultiBatchLedger();
        }

        var wrongSource = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.WebRequest, operation,
            binding with { SourceDatabaseSha256 = new('E', 64) }, web, key);
        Expect(await Read(wrongSource, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        Expect(await Read(webProof, web, new('E', 64), binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Mismatch);
        Expect(await Read(webProof, web, binding.TemplateResourceHash, new('E', 64)),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Mismatch);

        var pending = intent with { OperationId = Guid.NewGuid(), Reason = "original queued payload" };
        byte[] queue = FreezeOutbox("Queued");
        var queueProof = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.MailOutbox, pending.OperationId, binding, queue, key);
        Expect(await Read(queueProof, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Absent, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=1");
        await SeedLedgerAsync(db, state.Modules, migration, source, 2, splitRoles: false, token, legacyReceipts: true);
        await ChangeLedger("INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) SELECT character_id,1,receipts_json FROM local_character_receipts WHERE character_id=7; UPDATE local_character_receipts SET receipts_json=X'7B7D' WHERE character_id=7");
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE local_character_receipt_appends SET append_no=2 WHERE character_id=7");
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE local_character_receipt_appends SET append_no=1 WHERE character_id=7; UPDATE local_character_receipts r JOIN local_character_receipt_appends a ON a.character_id=r.character_id SET r.receipts_json=a.receipts_json WHERE r.character_id=7");
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await ChangeLedger("DELETE FROM local_character_receipt_appends WHERE character_id=7");
        await RestoreMultiBatchLedger();
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        Expect(await Read(queueProof, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE s9a1_storage_state SET phase='Validated',write_admission_opened=0");
        Expect(await Read(queueProof, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        await ChangeLedger("UPDATE s9a1_storage_state SET writer_generation=0");
        Expect(await Read(queueProof, queue, new('E', 64), null),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Mismatch);
        Expect(await Read(queueProof, [.. queue, (byte)' '], binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Unverified);
        Expect(await Read(queueProof with { FormatVersion = 2 }, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Unsupported, LegacyGmResourceMatch.Unverified);
        Expect(await Read(queueProof with { AuthenticationTag = new('F', 64) }, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Unverified);
        Expect(await LegacyGmReceiptReconciler.ReconcileAsync(fixture.Factory, Guid.NewGuid(), queueProof,
            queue, key, binding.TemplateResourceHash, null, token),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Unverified);

        byte[] delivered = FreezeOutbox("Delivered");
        var deliveredProof = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.MailOutbox, pending.OperationId, binding, delivered, key);
        Expect(await Read(deliveredProof, delivered, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        using (var orphan = db.CreateCommand())
        {
            orphan.CommandText = "UPDATE local_entry_characters SET gameplay_json=@gameplay WHERE id=7";
            orphan.Parameters.Add("@gameplay", MySqlDbType.LongBlob).Value = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Mailbox = new { DeliveryReceipts = new Dictionary<string, object> { [$"gm-mail:{pending.OperationId:N}"] = new { MailId = mailId } } }
            });
            await orphan.ExecuteNonQueryAsync(token);
        }
        Expect(await Read(queueProof, queue, binding.TemplateResourceHash, null),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);

        await StoreReceipt(8, receipt);
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await StoreReceipt(8, null);
        await StoreReceipt(7, receipt with { Input = input.Replace("AuthorizedLocalGmMail/v1", "AuthorizedLocalGmMail/v2") });
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Unsupported, LegacyGmResourceMatch.Match);
        await StoreReceipt(7, receipt with { Input = input.Replace("\"Count\":3", "\"Count\":4") });
        Expect(await Read(webProof, web, binding.TemplateResourceHash, binding.SourcePvfSha256),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);

        byte[] FreezeOutbox(string outboxState) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            Intent = pending, State = outboxState, Created = DateTimeOffset.UtcNow,
            ResourceHash = binding.TemplateResourceHash, Result = (string?)null
        });

        Task<LegacyGmReconciliation> Read(LegacyGmFrozenIntentProof proof, byte[] frozen, string? resource, string? pvf) =>
            LegacyGmReceiptReconciler.ReconcileAsync(fixture.Factory, state.DatabaseId, proof, frozen, key, resource, pvf, token);

        Task RestoreMultiBatchLedger() => SeedLedgerAsync(db, state.Modules, migration, source, 2, splitRoles: true, token);

        async Task ChangeLedger(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task StoreReceipt(int character, LocalRewardReceipt? value)
        {
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE local_character_receipts SET receipts_json=@receipt WHERE character_id=@id";
            update.Parameters.AddWithValue("@id", character);
            update.Parameters.Add("@receipt", MySqlDbType.LongBlob).Value = value is null ? "{}"u8.ToArray() : Encode(value);
            await update.ExecuteNonQueryAsync(token);
        }
    }

    private static async Task ReconcileReviewed()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Sql("""
            INSERT INTO local_entry_accounts(account,phase) VALUES ('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES (7,'local',0,'Ab','ab',0,1,0,9,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100),
                       (8,'local',1,'Ac','ac',0,1,0,9,X'7B7D',REPEAT('A',64),38,0,0,0,0,3,100);
            INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(7,X'7B7D'),(8,X'7B7D');
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] migration = RandomNumberGenerator.GetBytes(32), normalized = Convert.FromHexString(new string('E', 64));
        await SeedLedgerAsync(db, state.Modules, migration, normalized, 2, splitRoles: true, token, legacyReceipts: true);
        var (ledger, ledgerRows, batches) = await FingerprintAsync(db, migration, normalized, token);
        var binding = new LegacyGmReviewedBinding(state.DatabaseId, fixture.Factory.ServerUuid, fixture.Factory.Port,
            fixture.Schema, state.Modules, new('A', 64), Convert.ToHexString(normalized), new('B', 64), null,
            new('D', 64), new('F', 64), new('1', 64), Convert.ToHexString(migration), ledger, ledgerRows, batches,
            LegacyGmClosedDisposition.Absent);
        var pending = new LocalGmMailGrantCommand("local", 7, 110, 3, Guid.NewGuid(), "frozen pending");
        var committed = pending with { OperationId = Guid.NewGuid(), Reason = "frozen committed" };
        byte[] pendingRaw = Freeze(pending), committedRaw = Freeze(committed);
        var pendingProof = SignReviewed(LegacyGmIntentKind.MailOutbox, pending.OperationId, binding, pendingRaw, key);
        var readyProof = SignReviewed(LegacyGmIntentKind.MailOutbox, committed.OperationId,
            binding with { ClosedDisposition = LegacyGmClosedDisposition.Ready }, committedRaw, key);
        var v1 = LegacyGmReceiptReconciler.Sign(LegacyGmIntentKind.MailOutbox, pending.OperationId,
            new(binding.DatabaseId, binding.OriginalSha256, binding.SourcePvfSha256, null, binding.TemplateResourceHash), pendingRaw, key);
        Expect(await LegacyGmReceiptReconciler.ReconcileAsync(fixture.Factory, state.DatabaseId, v1, pendingRaw, key,
            binding.TemplateResourceHash, null, token), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);

        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Absent, LegacyGmResourceMatch.Match);
        Expect(await Read(pendingProof, pendingRaw, pvf: ""), LegacyGmReconciliationStatus.Unsupported, LegacyGmResourceMatch.Unverified);
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await SetReceipt(committed, 7);
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        Expect(await Read(readyProof with { Binding = readyProof.Binding with { OriginalSha256 = new('9', 64) } }, committedRaw),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Unverified);
        Expect(await Read(SignReviewed(LegacyGmIntentKind.MailOutbox, pending.OperationId,
            binding with { Port = binding.Port == 65535 ? 65534u : binding.Port + 1 }, pendingRaw, key), pendingRaw),
            LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Unverified);
        await Sql("UPDATE s9a1_import_ledger SET row_count=2 WHERE table_name='local_entry_accounts'");
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await Sql("UPDATE s9a1_import_ledger SET row_count=1 WHERE table_name='local_entry_accounts'");
        await Sql("UPDATE s9a1_import_ledger SET payload_sha256=UNHEX(REPEAT('55',32)) WHERE batch_no=0");
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await Sql("UPDATE s9a1_import_ledger SET payload_sha256=UNHEX(REPEAT('CC',32)) WHERE batch_no=0");

        string delivery = JsonSerializer.Serialize(new
        {
            Mailbox = new { DeliveryReceipts = new Dictionary<string, object> { [$"GM-MAIL:{pending.OperationId:D}"] = new { } } }
        });
        await SetGameplay(delivery);
        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await SetGameplay("""{"Mailbox":{},"Mailbox":{"DeliveryReceipts":{}}}""");
        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Unsupported, LegacyGmResourceMatch.Match);
        await SetGameplay("{}");

        await Sql("UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=1");
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        await SetMarker("storage-activation/mysql-v1", binding.ApprovalSha256);
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await SetMarker("storage-activation/mysql-v2", new('9', 64));
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await SetMarker("storage-activation/mysql-v2", binding.ApprovalSha256);
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);
        await Sql("UPDATE s9a1_storage_state SET phase='Validated',write_admission_opened=0,writer_generation=0");
        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Mismatch, LegacyGmResourceMatch.Match);
        await Sql("UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=1");
        await Sql("UPDATE s9a1_storage_state SET writer_generation=7,writer_connection=123");
        Expect(await Read(readyProof, committedRaw, pvf: new('8', 64)), LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Mismatch);
        await SetReceipt(pending, 7);
        Expect(await Read(pendingProof, pendingRaw), LegacyGmReconciliationStatus.Ready, LegacyGmResourceMatch.Match);
        await Sql("UPDATE local_character_receipts SET receipts_json=X'7B7D' WHERE character_id=7");
        Expect(await Read(readyProof, committedRaw), LegacyGmReconciliationStatus.Unavailable, LegacyGmResourceMatch.Match);

        byte[] Freeze(LocalGmMailGrantCommand intent) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            Intent = intent, State = "Queued", Created = DateTimeOffset.UtcNow,
            ResourceHash = binding.TemplateResourceHash, Result = (string?)null
        });

        Task<LegacyGmReconciliation> Read(LegacyGmReviewedProof proof, byte[] frozen, string? pvf = null) =>
            LegacyGmReceiptReconciler.ReconcileReviewedAsync(fixture.Factory, state.DatabaseId, proof, frozen, key,
                binding.TemplateResourceHash, pvf ?? binding.SourcePvfSha256, token);

        async Task Sql(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task SetGameplay(string raw)
        {
            using var command = new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@value WHERE id=8", db);
            command.Parameters.AddWithValue("@value", Encoding.UTF8.GetBytes(raw));
            await command.ExecuteNonQueryAsync(token);
        }

        async Task SetReceipt(LocalGmMailGrantCommand intent, ushort owner)
        {
            string receiptKey = $"gm-mail:{intent.OperationId:N}";
            string input = JsonSerializer.Serialize(new
            {
                Source = "LocalOperator", Version = "AuthorizedLocalGmMail/v1", intent.Account, intent.Character,
                intent.TemplateId, intent.Count, intent.OperationId, intent.Reason, ResourceHash = binding.TemplateResourceHash
            });
            string result = JsonSerializer.Serialize(new LocalGmMailAuditResult(
                LocalMailboxRules.StableId($"mail:{intent.Character}:{receiptKey}"), intent.TemplateId, intent.Count, binding.TemplateResourceHash));
            using var command = new MySqlCommand("UPDATE local_character_receipts SET receipts_json=@raw WHERE character_id=@owner", db);
            command.Parameters.AddWithValue("@raw", Encode(new(receiptKey, input, result, 8)));
            command.Parameters.AddWithValue("@owner", owner);
            await command.ExecuteNonQueryAsync(token);
        }

        async Task SetMarker(string policy, string approval)
        {
            const string markerKey = "storage-activation/mysql-v1";
            string backup = new('5', 64);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = policy, binding.DatabaseId, binding.ServerUuid, binding.Database, binding.Port, binding.Modules,
                PreviousWriterGeneration = 0L, WriterGeneration = 1L, ManifestSha256 = new string('6', 64), BackupSha256 = backup,
                SourceSha256 = binding.NormalizedSha256, binding.MigrationId,
                Review = new MySqlReviewedActivationEvidence(approval, binding.OriginalSha256, binding.NormalizedSha256,
                    binding.MigrationId, binding.LedgerSha256, backup, new('7', 64), new('8', 64), new('9', 64),
                    new('A', 64), new('B', 64))
            });
            using var command = new MySqlCommand("""
                INSERT IGNORE INTO foundation_key_buckets(key_hash) VALUES(@hash);
                INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(@hash,1,@key,@raw)
                ON DUPLICATE KEY UPDATE `value`=@raw;
                """, db);
            command.Parameters.AddWithValue("@key", Encoding.UTF8.GetBytes(markerKey));
            command.Parameters.AddWithValue("@hash", SHA256.HashData(Encoding.UTF8.GetBytes(markerKey)));
            command.Parameters.AddWithValue("@raw", bytes);
            await command.ExecuteNonQueryAsync(token);
        }
    }

    internal static LegacyGmReviewedProof SignReviewed(LegacyGmIntentKind kind, Guid operation, LegacyGmReviewedBinding binding,
        byte[] frozen, byte[] key)
    {
        string frozenSha = Convert.ToHexString(SHA256.HashData(frozen));
        string preimage = string.Join('\n', "S9A1/LegacyGmReceipt/v2", ((int)kind).ToString(CultureInfo.InvariantCulture),
            operation.ToString("N"), binding.DatabaseId.ToString("N"), binding.ServerUuid.ToString("N"),
            binding.Port.ToString(CultureInfo.InvariantCulture), binding.Database, binding.Modules,
            binding.OriginalSha256, binding.NormalizedSha256, binding.SourcePvfSha256, binding.LegacyWebSourceIdentity ?? "",
            binding.TemplateResourceHash, binding.FreezeReviewSha256, binding.ApprovalSha256, binding.MigrationId,
            binding.LedgerSha256, binding.LedgerRowsSha256, binding.Batches.ToString(CultureInfo.InvariantCulture),
            ((int)binding.ClosedDisposition).ToString(CultureInfo.InvariantCulture), frozenSha);
        return new(2, kind, operation, binding, frozenSha,
            Convert.ToHexString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(preimage))));
    }

    internal static async Task<(string Ledger, string Rows, long Batches)> FingerprintAsync(MySqlConnection db,
        byte[] migration, byte[] normalized, CancellationToken token)
    {
        using var traditional = new MemoryStream();
        using var exact = new MemoryStream();
        using var frame = new BinaryWriter(exact);
        traditional.Write("S9A1-ImportLedger/v1\n"u8);
        traditional.Write(migration);
        traditional.Write(normalized);
        frame.Write("S9A1/LegacyGmLedgerRows/v2\n"u8);
        using var command = new MySqlCommand("""
            SELECT batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count
            FROM s9a1_import_ledger ORDER BY batch_no
            """, db);
        long batches = 0;
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            byte[] table = rows.GetFieldValue<byte[]>(3), payload = rows.GetFieldValue<byte[]>(4);
            traditional.Write(payload);
            frame.Write(rows.GetInt64(0));
            frame.Write(rows.GetFieldValue<byte[]>(1));
            frame.Write(rows.GetFieldValue<byte[]>(2));
            frame.Write(table.Length);
            frame.Write(table);
            frame.Write(payload);
            frame.Write(rows.GetInt64(5));
            batches++;
        }
        return (Convert.ToHexString(SHA256.HashData(traditional.ToArray())),
            Convert.ToHexString(SHA256.HashData(exact.ToArray())), batches);
    }

    internal static async Task SeedLedgerAsync(MySqlConnection db, string modules, byte[] migration, byte[] source,
        int roleCount, bool splitRoles, CancellationToken token, bool legacyReceipts=false)
    {
        using var command = new MySqlCommand("DELETE FROM s9a1_import_ledger", db);
        await command.ExecuteNonQueryAsync(token);
        command.CommandText = """
            INSERT INTO s9a1_import_ledger(batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count)
            VALUES(@ordinal,@migration,@source,@table,UNHEX(REPEAT('CC',32)),@count)
            """;
        var ordinal = command.Parameters.Add("@ordinal", MySqlDbType.Int64);
        command.Parameters.AddWithValue("@migration", migration);
        command.Parameters.AddWithValue("@source", source);
        var table = command.Parameters.Add("@table", MySqlDbType.VarBinary);
        var count = command.Parameters.Add("@count", MySqlDbType.Int64);
        long next = 0;
        foreach (var definition in modules.Split(',').SelectMany(MySqlSchemaDefinition.ForModule))
        {
            if (definition.Name == MySqlSchemaMigrations.ReceiptGenerationTable) continue;
            if (legacyReceipts && definition.Name == "local_character_receipt_appends") continue;
            table.Value = System.Text.Encoding.ASCII.GetBytes(definition.Name);
            long rows = definition.Name switch
            {
                "local_entry_accounts" => 1,
                "local_entry_characters" or "local_character_receipts" => roleCount,
                _ => 0
            };
            int batches = splitRoles && definition.Name is "local_entry_characters" or "local_character_receipts"
                ? Math.Max(1, roleCount) : 1;
            for (int batch = 0; batch < batches; batch++)
            {
                ordinal.Value = next++;
                count.Value = rows / batches;
                await command.ExecuteNonQueryAsync(token);
            }
        }
    }

    private static byte[] Encode(LocalRewardReceipt value) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, LocalRewardReceipt> { [value.Key] = value });

    private static void Expect(LegacyGmReconciliation actual, LegacyGmReconciliationStatus status, LegacyGmResourceMatch match)
    {
        Check.Equal(status, actual.Status);
        Check.Equal(match, actual.ResourceMatch);
    }
}
