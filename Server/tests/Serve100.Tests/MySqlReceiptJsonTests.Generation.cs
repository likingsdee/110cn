using System.Collections.Immutable;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task GenerationMutations()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        await SetStoredAsync(fixture.Factory, CacheOriginal, token);
        await CacheInsertCharacterAsync(fixture.Factory, 2, 1, "{}"u8.ToArray(), token);
        await using var db = await fixture.Factory.OpenAsync(token);
        using var sql = db.CreateCommand();
        async Task<byte[]> Generation()
        {
            sql.CommandText = "SELECT receipt_generation FROM local_character_receipt_generations WHERE character_id=1";
            return (byte[])(await sql.ExecuteScalarAsync(token))!;
        }
        byte[] prior = await Generation();
        // Every event invalidates the token, even a byte-identical UPDATE.
        foreach (string mutation in new[]
        {
            "UPDATE local_character_receipts SET receipts_json=receipts_json WHERE character_id=1",
            "INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,1,'{\"extra\":{\"Key\":\"extra\",\"Input\":\"i\",\"Result\":\"r\",\"Future\":\"A\"}}')",
            "UPDATE local_character_receipt_appends SET receipts_json=REPLACE(receipts_json,'\"A\"','\"B\"') WHERE character_id=1",
            "UPDATE local_character_receipt_appends SET character_id=2 WHERE character_id=1",
            "UPDATE local_character_receipt_appends SET character_id=1 WHERE character_id=2",
            "DELETE FROM local_character_receipt_appends WHERE character_id=1",
            "DELETE FROM local_character_receipts WHERE character_id=1",
            "INSERT INTO local_character_receipts(character_id) VALUES(1)"
        })
        {
            sql.CommandText = mutation;
            await sql.ExecuteNonQueryAsync(token);
            byte[] next = await Generation();
            Check.Equal(32, next.Length);
            Check.True(!prior.AsSpan().SequenceEqual(next), "A physical receipt mutation retained its generation token");
            prior = next;
        }
        var before = await CacheReadAsync(fixture.Factory, store, Character, token);
        using (var abandoned = await BeginLockedWriteAsync(lease, token))
        {
            var expected = await store.SaveReceiptJsonAsync(abandoned.Connection, abandoned.Transaction, Character,
                before.Values.Add(NewReceipt.Key, NewReceipt), before.Memo, token);
            Check.True(expected is not null && !expected.Generation.AsSpan().SequenceEqual(before.Memo!.Generation.AsSpan()));
        }
        Check.Bytes(prior, await Generation());
        Check.Equal(0, (await CacheReadAsync(fixture.Factory, store, Character, token)).Values.Count);
    }

    private static async Task GenerationOwnerMemo()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        string body = new('H', 65_000);
        var history = Enumerable.Range(0, 520).ToImmutableDictionary(i => $"history:{i}",
            i => new LocalRewardReceipt($"history:{i}", body, "unchanged", 9));
        await SetStoredAsync(fixture.Factory, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(history), token);
        var store = new MySqlStateStore(lease);
        var initial = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.True(initial.Memo!.Length > 32 * 1024 * 1024);
        // A new channel connection has no session snapshot yet. A still-live
        // parsed history may be shared only after rechecking the DB generation.
        var reconnected = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.True(ReferenceEquals(initial.Memo, reconnected.Memo), "Channel reconnect reread a still-live oversized history");
        await using (var external = await fixture.Factory.OpenAsync(token))
            await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "channel:external", token);
        var changed = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.True(changed.Values.ContainsKey("channel:external") && !ReferenceEquals(initial.Values, changed.Values));
        initial = changed;
        using var write = await BeginLockedWriteAsync(lease, token);
        async Task<long> BytesSent()
        {
            using var command = write.Connection.CreateCommand();
            command.Transaction = write.Transaction;
            command.CommandText = "SHOW SESSION STATUS LIKE 'Bytes_sent'";
            await using var rows = await command.ExecuteReaderAsync(token);
            Check.True(await rows.ReadAsync(token));
            return long.Parse(rows.GetString(1), System.Globalization.CultureInfo.InvariantCulture);
        }
        long start = await BytesSent();
        var before = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, candidate: initial.Memo);
        Check.True(ReferenceEquals(initial.Values, before.Values));
        var added = before.Values.Add(NewReceipt.Key, NewReceipt);
        var next = await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character, added, before.Memo, token,
            validatedAdditions: [NewReceipt]);
        Check.True(next is not null);
        Check.True(next!.Segments.IsEmpty && next.SegmentDigests.IsEmpty, "An owner token retained the physical receipt history");
        var actual = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, expected: next);
        Check.Equal(history.Count + 2, actual.Values.Count);
        Check.True(await BytesSent() - start < 64 * 1024, "A validated owner memo retransferred oversized history");
        Check.True(ReferenceEquals(added, actual.Values));
    }

    private static async Task GenerationUpgrade()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using (var lease = await ActivateAsync(fixture.Factory, token))
        {
            var store = new MySqlStateStore(lease);
            await SetStoredAsync(fixture.Factory, CacheOriginal, token);
            await AppendAsync(lease, store, NewReceipt, token);
        }
        await using var db = await fixture.Factory.OpenAsync(token);
        var state = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!;
        using var sql = db.CreateCommand();
        async Task Execute(string command)
        {
            sql.CommandText = command;
            await sql.ExecuteNonQueryAsync(token);
        }
        async Task<byte[]> Blob(string table)
        {
            sql.CommandText = $"SELECT receipts_json FROM {table} WHERE character_id=1";
            return (byte[])(await sql.ExecuteScalarAsync(token))!;
        }
        byte[] originalBase = await Blob("local_character_receipts"), originalAppend = await Blob("local_character_receipt_appends");
        // Recreate the exact published prior schema, then every meaningful
        // committed prefix of the new derived table/trigger/marker migration.
        foreach (int prefix in new[] { 0, 1, 4, 6 })
        {
            await Execute("ALTER TABLE local_character_receipts DROP CHECK local_character_receipts_chk_3, DROP COLUMN generation_format");
            var names = new List<string>();
            sql.CommandText = "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND TRIGGER_NAME LIKE 'next_receipt_%' ORDER BY TRIGGER_NAME";
            await using (var rows = await sql.ExecuteReaderAsync(token))
                while (await rows.ReadAsync(token)) names.Add(rows.GetString(0));
            foreach (string name in names.Skip(prefix)) await Execute($"DROP TRIGGER `{name}`");
            if (prefix == 0) await Execute("DROP TABLE local_character_receipt_generations");
            Check.Equal(state, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, state.DatabaseId));
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, token);
            Check.Bytes(originalBase, await Blob("local_character_receipts"));
            Check.Bytes(originalAppend, await Blob("local_character_receipt_appends"));
        }
        await Execute("DROP TRIGGER next_receipt_append_update");
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory,
            ["foundation", "local-entry"], token, state.DatabaseId));
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, token));
        // Marked tables never silently rebuild missing generation history.
        await Execute("DROP TABLE local_character_receipt_generations");
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory,
            ["foundation", "local-entry"], token, state.DatabaseId));
        Check.True(!(await MySqlSchemaValidator.ReadTablesAsync(db, token)).ContainsKey("local_character_receipt_generations"));
    }
}
