using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private const int Character = 1;
    private static readonly LocalRewardReceipt NewReceipt = new("appended:雪山", "new input", "new result", 10);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Large history sweep preserves dependent rewards across interruption and expires only seven-day archives", LargeReceiptSweep);
        yield return ("Receipt maintenance bounds memory, cache age and failed retries", ReceiptMaintenanceBudgets);
        yield return ("Roster weekly reads skip oversized cold histories, reuse sealed login and reject stale generations", WeeklyLoginHistory);
        yield return ("MySQL receipt window preserves prefix and generation while expiring archives", ReceiptWindowMySql);
        yield return ("Receipt integrity append parser rejects duplicate keys while preserving legacy interpretation", DuplicateAppendKeys);
        yield return ("MySQL receipt generation seals every physical mutation and rolls back with history", GenerationMutations);
        yield return ("MySQL receipt generation maintenance resumes before its marker and rejects lost seals", GenerationUpgrade);
        yield return ("MySQL receipt owner memo stays warm beyond the shared cache budget", GenerationOwnerMemo);
        yield return ("MySQL receipt long append history reads only its proven suffix and keeps explicit cold audits", IncrementalHistoryCost);
        yield return ("MySQL receipt suffix proof rejects rolled back reused append numbers and preserves snapshot isolation", IncrementalPrefixIntegrity);
        yield return ("MySQL receipt prefix seal upgrade preserves bytes and resumes each supported DDL prefix", PrefixSealUpgrade);
        yield return ("MySQL receipt prefix seals resume a prior fresh preparation before generation guards existed", PrefixSealPreparingUpgrade);
        yield return ("MySQL receipt memo identifies ordered document lengths and digests across append and rollback", DocumentDigests);
        yield return ("MySQL receipt current lock proof transfers bounded metadata and rejects changed document boundaries", BoundedLockProof);
        yield return ("MySQL receipt long history verification avoids per-document digest and parsing copies", LongHistoryVerificationCost);
        yield return ("MySQL receipt append keeps the original history blob unchanged", AppendKeepsBase);
        yield return ("MySQL receipt chunks reject gaps duplicate history and same-length stale append proofs", AppendCorruption);
        yield return ("MySQL receipt upgrade resumes before format marker and refuses a missing marked history table", AppendUpgrade);
        yield return ("MySQL receipts preserve original binary JSON and roll back suffixes with their outer write", PreserveAndRollback);
        yield return ("MySQL receipts reject malformed JSON and same-length stale history", CorruptAndStale);
        yield return ("MySQL receipt cache scopes identical append proofs to each character and rechecks edits rollback and interleaving", CacheScopeAndCoherence);
        yield return ("MySQL receipt cache budgets count backing bytes entries replacements and scoped uncacheable histories", CacheBudgets);
        yield return ("MySQL receipts append without rewriting history beyond 32 MiB", LargeHistory);
        yield return ("Retired dungeon receipts leave bounded online history with recoverable source blocks", RetiredRunArchive);
        yield return ("Offline receipt archival yields to login and resumes per character after interruption", OfflineArchiveLoginPriority);
        yield return ("Receipt retention preserves original block order and avoids reinserting retained history", RetentionWriteCost);
        yield return ("Receipt archive upgrades v2 idempotently and rejects a lost marked archive", ReceiptArchiveUpgrade);
        yield return ("Receipt retention preserves numeric story dependencies and unknown formats", RetentionDependencies);
        yield return ("Slow SQL optimizations: AiScriptIndex=0 retention, receipt fragment merging with prefix reuse, and zero-temp-table pickup JSON parser", SlowSqlOptimizationRules);
    }

    private static async Task PreserveAndRollback()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        byte[] original = Encoding.UTF8.GetBytes("""
              { "legacy:中文": {
                 "Key":"legacy:中文", "Input":"源", "Result":"初", "Result":"旧", "Revision":9,
                 "Future":{"Amount":0,"Amount":18446744073709551615,"Title":"雪"}
              } }
            """ + "\t\r\n");
        await SetStoredAsync(fixture.Factory, original, token);
        using (var abandoned = await BeginLockedWriteAsync(lease, token))
        {
            var prior = await store.ReadReceiptJsonAsync(abandoned.Connection, abandoned.Transaction, Character, token);
            Check.Equal("旧", prior.Values["legacy:中文"].Result);
            var expected = await store.SaveReceiptJsonAsync(abandoned.Connection, abandoned.Transaction, Character, prior.Values.Add(NewReceipt.Key, NewReceipt),
                prior.Memo, token);
            Check.True(expected is not null);
            var staged = await store.ReadReceiptJsonAsync(abandoned.Connection, abandoned.Transaction, Character, token, expected);
            Check.Equal(2, staged.Values.Count);
        }
        Check.Bytes(original, await ReadStoredAsync(fixture.Factory, token));
        var rolledBack = await ColdReadAsync(fixture.Factory, store, token);
        Check.Equal(1, rolledBack.Count);
        Check.True(!rolledBack.ContainsKey(NewReceipt.Key));

        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_receipts BEFORE INSERT ON local_character_receipt_appends
                FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic receipt write failure'
                """;
            await command.ExecuteNonQueryAsync(token);
        }
        await Check.ThrowsAsync<MySqlException>(async () =>
        {
            using var write = await BeginLockedWriteAsync(lease, token);
            using var debit = write.Connection.CreateCommand();
            debit.Transaction = write.Transaction;
            debit.CommandText = "UPDATE local_entry_characters SET gold=99 WHERE id=1";
            Check.Equal(1, await debit.ExecuteNonQueryAsync(token));
            var prior = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token);
            await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character, prior.Values.Add(NewReceipt.Key, NewReceipt),
                prior.Memo, token);
            write.Commit();
        });
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var command = db.CreateCommand();
            command.CommandText = "SELECT gold FROM local_entry_characters WHERE id=1";
            Check.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
            command.CommandText = "DROP TRIGGER fail_receipts";
            await command.ExecuteNonQueryAsync(token);
        }
        Check.Bytes(original, await ReadStoredAsync(fixture.Factory, token));

        await AppendAsync(lease, store, NewReceipt, token);
        byte[] saved = await ReadStoredAsync(fixture.Factory, token);
        CheckOriginalBytes(original, saved);
        var restored = await ColdReadAsync(fixture.Factory, new MySqlStateStore(lease), token);
        Check.True(LocalItemRules.SameReceipt(NewReceipt, restored[NewReceipt.Key]));
        Check.Equal(2, restored.Count);
    }

    private static async Task CorruptAndStale()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        var before = new LocalRewardReceipt("historic", "input", "before", 9);
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(before.Key, before));
        await SetStoredAsync(fixture.Factory, original, token);
        ImmutableDictionary<string, LocalRewardReceipt> saved;
        MySqlStateStore.ReceiptJson? staleMemo;
        await using (var db = await fixture.Factory.OpenAsync(token))
        await using (var tx = await db.BeginTransactionAsync(token))
            (saved, staleMemo) = await store.ReadReceiptJsonAsync(db, tx, Character, token);
        Check.Equal("before", saved[before.Key].Result);

        byte[] changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Replace("before", "after!", StringComparison.Ordinal));
        Check.Equal(original.Length, changed.Length);
        await SetStoredAsync(fixture.Factory, changed, token);
        Check.Equal("after!", (await ColdReadAsync(fixture.Factory, store, token))[before.Key].Result);

        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var write = await BeginLockedWriteAsync(lease, token);
            await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character, saved.Add(NewReceipt.Key, NewReceipt), staleMemo, token);
        });
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var write = await BeginLockedWriteAsync(lease, token);
            var fresh = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token);
            await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character, saved.Add(NewReceipt.Key, NewReceipt), fresh.Memo, token);
        });
        Check.Bytes(changed, await ReadStoredAsync(fixture.Factory, token));

        foreach (string malformed in new[] { "null", """{"historic":null}""", """{"historic":[]}""" })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(malformed);
            await SetStoredAsync(fixture.Factory, bytes, token);
            await Check.ThrowsAsync<InvalidDataException>(() => ColdReadAsync(fixture.Factory, store, token));
            Check.Bytes(bytes, await ReadStoredAsync(fixture.Factory, token));
        }
    }

    private static async Task LargeHistory()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        string body = new('H', 65_000);
        var history = Enumerable.Range(0, 520).ToImmutableDictionary(i => $"history:{i}",
            i => new LocalRewardReceipt($"history:{i}", body, "unchanged", 9));
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(history);
        Check.True(original.Length > 32 * 1024 * 1024);
        await SetStoredAsync(fixture.Factory, original, token);
        await AppendAsync(lease, store, NewReceipt, token);
        CheckOriginalBytes(original, await ReadStoredAsync(fixture.Factory, token));
        var restored = await ColdReadAsync(fixture.Factory, new MySqlStateStore(lease), token);
        Check.Equal(history.Count + 1, restored.Count);
        foreach (var pair in history)
            Check.True(LocalItemRules.SameReceipt(pair.Value, restored[pair.Key]));
        Check.True(LocalItemRules.SameReceipt(NewReceipt, restored[NewReceipt.Key]));
    }

    private static void CheckOriginalBytes(byte[] original, byte[] saved)
    {
        int close = Array.LastIndexOf(original, (byte)'}');
        Check.True(saved.Length > original.Length);
        Check.True(saved.AsSpan(0, close).SequenceEqual(original.AsSpan(0, close)));
        Check.True(saved.AsSpan(saved.Length - (original.Length - close)).SequenceEqual(original.AsSpan(close)));
    }

    private static async Task<MySqlWriteLease> ActivateAsync(MySqlConnectionFactory factory, CancellationToken token)
    {
        var schema = await MySqlSchemaMigrations.PrepareAsync(factory, ["foundation", "local-entry"], token);
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES(1,'local',0,'Receipt','receipt',0,1,1,9,'{"Values":{}}',REPEAT('A',64),38,1,450,234,5,0,100);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',1);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            INSERT INTO local_character_receipts(character_id) VALUES(1);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1;
            """;
        await command.ExecuteNonQueryAsync(token);
        return await MySqlWriteLease.AcquireAsync(factory, schema.DatabaseId, token);
    }

    private static async Task<MySqlWriteTransaction> BeginLockedWriteAsync(MySqlWriteLease lease, CancellationToken token)
    {
        var write = await lease.BeginWriteAsync(token);
        try
        {
            using var command = write.Connection.CreateCommand();
            command.Transaction = write.Transaction;
            command.CommandText = "SELECT 1 FROM local_entry_accounts WHERE account='local' FOR UPDATE";
            Check.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
            command.CommandText = "SELECT id FROM local_entry_characters WHERE id=1 FOR UPDATE";
            Check.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
            return write;
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    private static async Task AppendAsync(MySqlWriteLease lease, MySqlStateStore store, LocalRewardReceipt receipt, CancellationToken token)
    {
        using var write = await BeginLockedWriteAsync(lease, token);
        var prior = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token);
        await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character, prior.Values.Add(receipt.Key, receipt),
            prior.Memo, token);
        write.Commit();
    }

    private static async Task<ImmutableDictionary<string, LocalRewardReceipt>> ColdReadAsync(
        MySqlConnectionFactory factory, MySqlStateStore store, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        await using var tx = await db.BeginTransactionAsync(token);
        return (await store.ReadReceiptJsonAsync(db, tx, Character, token)).Values;
    }

    private static async Task SetStoredAsync(MySqlConnectionFactory factory, byte[] bytes, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE local_character_receipts SET receipts_json=@value WHERE character_id=1";
        command.Parameters.Add("@value", MySqlDbType.LongBlob).Value = bytes;
        Check.Equal(1, await command.ExecuteNonQueryAsync(token));
    }

    private static async Task<byte[]> ReadStoredAsync(MySqlConnectionFactory factory, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT receipts_json FROM local_character_receipts WHERE character_id=1";
        byte[] original = (byte[])(await command.ExecuteScalarAsync(token))!;
        command.CommandText = "SELECT receipts_json FROM local_character_receipt_appends WHERE character_id=1 ORDER BY append_no";
        await using var rows = await command.ExecuteReaderAsync(token);
        // Independent logical export oracle: preserve original spelling/unknown
        // fields while joining the separately stored addition objects.
        while (await rows.ReadAsync(token))
        {
            byte[] added = rows.GetFieldValue<byte[]>(0);
            int close = Array.LastIndexOf(original, (byte)'}');
            using var parsed = JsonDocument.Parse(original);
            bool empty = !parsed.RootElement.EnumerateObject().Any();
            byte[] suffix = added[1..^1];
            using var output = new MemoryStream();
            output.Write(original.AsSpan(0, close));
            if (!empty) output.WriteByte((byte)',');
            output.Write(suffix);
            output.Write(original.AsSpan(close));
            original = output.ToArray();
        }
        return original;
    }
}
