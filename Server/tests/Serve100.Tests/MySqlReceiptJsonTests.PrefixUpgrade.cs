using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task PrefixSealPreparingUpgrade()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        using var sql = db.CreateCommand();
        var names = new List<string>();
        sql.CommandText = "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND TRIGGER_NAME LIKE 'next_receipt_%'";
        await using (var rows = await sql.ExecuteReaderAsync(token))
            while (await rows.ReadAsync(token)) names.Add(rows.GetString(0));
        foreach (string name in names)
        { sql.CommandText = $"DROP TRIGGER `{name}`"; await sql.ExecuteNonQueryAsync(token); }
        sql.CommandText = """
            ALTER TABLE local_character_receipts DROP CHECK local_character_receipts_chk_3,
              DROP COLUMN generation_format, ADD COLUMN generation_format tinyint NOT NULL DEFAULT '1' AFTER append_format,
              ADD CONSTRAINT local_character_receipts_chk_3 CHECK ((generation_format = 1));
            ALTER TABLE local_character_receipt_appends DROP COLUMN insert_generation;
            DROP TABLE local_character_receipt_generations;
            UPDATE s9a1_storage_state SET phase='Preparing' WHERE singleton=1
            """;
        await sql.ExecuteNonQueryAsync(token);
        Check.Equal(state, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, state.DatabaseId));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, token);
    }

    private static async Task PrefixSealUpgrade()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        var token = deadline.Token;
        foreach (int prefix in new[] { 0, 1, 2, 3, 5, 9 })
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync(token);
            await using (var lease = await ActivateAsync(fixture.Factory, token))
            {
                await SetStoredAsync(fixture.Factory, CacheOriginal, token);
                await AppendAsync(lease, new MySqlStateStore(lease), NewReceipt, token);
            }
            await using var db = await fixture.Factory.OpenAsync(token);
            using var sql = db.CreateCommand();
            async Task Execute(string text) { sql.CommandText = text; await sql.ExecuteNonQueryAsync(token); }
            async Task<byte[]> Blob(string table)
            {
                sql.CommandText = $"SELECT receipts_json FROM {table} WHERE character_id=1";
                return (byte[])(await sql.ExecuteScalarAsync(token))!;
            }
            byte[] originalBase = await Blob("local_character_receipts"), originalAppend = await Blob("local_character_receipt_appends");
            var guards = new List<(string Name, string Table, string Event, string Timing, string Statement)>();
            sql.CommandText = "SELECT TRIGGER_NAME,EVENT_OBJECT_TABLE,EVENT_MANIPULATION,ACTION_TIMING,ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND TRIGGER_NAME LIKE 'next_receipt_%' ORDER BY TRIGGER_NAME";
            await using (var rows = await sql.ExecuteReaderAsync(token))
                while (await rows.ReadAsync(token)) guards.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4)));
            foreach (var guard in guards) await Execute($"DROP TRIGGER `{guard.Name}`");
            await Execute("ALTER TABLE local_character_receipts DROP CHECK local_character_receipts_chk_3");
            await Execute("UPDATE local_character_receipts SET generation_format=1");
            await Execute("ALTER TABLE local_character_receipts ALTER generation_format SET DEFAULT 1, ADD CONSTRAINT local_character_receipts_chk_3 CHECK ((generation_format = 1))");
            await Execute("ALTER TABLE local_character_receipt_generations DROP COLUMN prefix_generation");
            await Execute("ALTER TABLE local_character_receipt_appends DROP COLUMN insert_generation");
            foreach (var guard in guards.Where(guard => guard.Timing == "AFTER"))
            {
                static string Reset(string row) => $"INSERT INTO local_character_receipt_generations(character_id,receipt_generation) VALUES({row}.character_id,RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)";
                string old = guard.Event == "UPDATE" ? $"BEGIN {Reset("OLD")}; {Reset("NEW")}; END" : Reset(guard.Event == "DELETE" ? "OLD" : "NEW");
                await Execute($"CREATE TRIGGER `{guard.Name}` AFTER {guard.Event} ON `{guard.Table}` FOR EACH ROW {old}");
            }
            if (prefix >= 1) await Execute("ALTER TABLE local_character_receipt_appends ADD COLUMN insert_generation binary(32) NOT NULL DEFAULT 0x" + new string('0', 64) + " AFTER receipts_sha256");
            if (prefix >= 2) await Execute("ALTER TABLE local_character_receipt_generations ADD COLUMN prefix_generation binary(32) NOT NULL DEFAULT 0x" + new string('0', 64) + " AFTER receipt_generation");
            foreach (var guard in guards.Take(Math.Max(0, prefix - 2)))
            {
                await Execute($"DROP TRIGGER IF EXISTS `{guard.Name}`");
                await Execute($"CREATE TRIGGER `{guard.Name}` {guard.Timing} {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}");
            }
            var state = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!;
            await Check.ThrowsAsync<InvalidDataException>(async () =>
            { await using var rejected = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, token); });
            Check.Equal(state, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, state.DatabaseId));
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, token);
            Check.Bytes(originalBase, await Blob("local_character_receipts"));
            Check.Bytes(originalAppend, await Blob("local_character_receipt_appends"));
            Check.Equal(state, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, state.DatabaseId));
        }
    }
}
