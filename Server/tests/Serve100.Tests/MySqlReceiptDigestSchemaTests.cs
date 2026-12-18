using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlReceiptDigestSchemaTests
{
    private static readonly string[] Tables = ["local_character_receipts", "local_character_receipt_appends"];
    private static readonly byte[] BaseBytes = Encoding.UTF8.GetBytes(" {\"旧\":{\"Future\":1,\"Future\":2}}\t\r\n");
    private static readonly byte[] AppendBytes = Encoding.UTF8.GetBytes("\n{\"new\":{\"Value\":\"雪\"}} ");

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL receipt digest fresh schema stores exact byte length and SHA256 and forbids manual values", GeneratedDigests);
        yield return ("MySQL receipt digest upgrade preserves append-format-2 bytes identity and lifecycle", UpgradePreservesBytes);
        yield return ("MySQL receipt digest upgrade resumes each committed table DDL prefix", ResumeTablePrefixes);
        yield return ("MySQL receipt digest upgrade rejects drift and incomplete generated pairs before DDL", RefuseDrift);
        yield return ("MySQL receipt digest upgrade refuses an active writer maintenance lock", RefuseActiveWriter);
    }

    private static async Task GeneratedDigests()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await RequireGeneratedColumnsAsync(db, token);
        await SeedAsync(db, token);
        await CheckDigestsAsync(db, BaseBytes, AppendBytes, token);

        byte[] changedBase = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(BaseBytes).Replace(":2", ":3", StringComparison.Ordinal));
        byte[] changedAppend = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(AppendBytes).Replace("雪", "雨", StringComparison.Ordinal));
        Check.Equal(BaseBytes.Length, changedBase.Length);
        Check.Equal(AppendBytes.Length, changedAppend.Length);
        foreach (var (table, bytes) in new[] { (Tables[0], changedBase), (Tables[1], changedAppend) })
        {
            using var edit = db.CreateCommand();
            edit.CommandText = $"UPDATE {table} SET receipts_json=@bytes WHERE character_id=1";
            edit.Parameters.Add("@bytes", MySqlDbType.LongBlob).Value = bytes;
            Check.Equal(1, await edit.ExecuteNonQueryAsync(token));
        }
        await CheckDigestsAsync(db, changedBase, changedAppend, token);
        foreach (string table in Tables)
        {
            await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(db, $"UPDATE {table} SET receipts_length=0 WHERE character_id=1", token));
            await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(db, $"UPDATE {table} SET receipts_sha256=REPEAT(X'00',32) WHERE character_id=1", token));
        }
        await CheckDigestsAsync(db, changedBase, changedAppend, token);
    }

    private static async Task UpgradePreservesBytes()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await SeedAsync(db, token);
        await ExecuteAsync(db, "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1", token);
        initial = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!;
        foreach (string table in Tables) await RemoveDigestsAsync(db, table, token);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            await using var rejected = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
        });
        Check.Equal(initial, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId));
        Check.Equal(initial, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId));
        await RequireGeneratedColumnsAsync(db, token);
        await CheckDigestsAsync(db, BaseBytes, AppendBytes, token);
        await using var lease = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
    }

    private static async Task ResumeTablePrefixes()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        // Each ALTER adds both generated columns atomically. Either table may
        // already be upgraded when a stopped maintenance process is restarted.
        foreach (int upgraded in new[] { 0, 1, 2, 3 })
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync(token);
            var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
            await using var db = await fixture.Factory.OpenAsync(token);
            await SeedAsync(db, token);
            for (int index = 0; index < Tables.Length; index++)
                if ((upgraded & (1 << index)) == 0) await RemoveDigestsAsync(db, Tables[index], token);
            Check.Equal(initial, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId));
            await RequireGeneratedColumnsAsync(db, token);
            await CheckDigestsAsync(db, BaseBytes, AppendBytes, token);
        }
    }

    private static async Task RefuseDrift()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        foreach (string drift in new[]
        {
            "ALTER TABLE local_character_receipt_appends ADD COLUMN receipts_length bigint unsigned GENERATED ALWAYS AS (octet_length(receipts_json)) STORED AFTER receipts_json",
            "ALTER TABLE local_character_receipt_appends ADD COLUMN receipts_length bigint unsigned NOT NULL DEFAULT '0' AFTER receipts_json, ADD COLUMN receipts_sha256 binary(32) DEFAULT NULL AFTER receipts_length",
            "ALTER TABLE local_character_receipt_appends ALTER CHECK ck_receipt_appends_json NOT ENFORCED",
            "ALTER TABLE local_entry_characters ALTER revision SET DEFAULT 7"
        })
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync(token);
            var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
            await using var db = await fixture.Factory.OpenAsync(token);
            await SeedAsync(db, token);
            foreach (string table in Tables) await RemoveDigestsAsync(db, table, token);
            await ExecuteAsync(db, drift, token);
            await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId));
            Check.Equal(0, await DigestColumnCountAsync(db, Tables[0], token));
            Check.Equal(initial, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        }
    }

    private static async Task RefuseActiveWriter()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await ExecuteAsync(db, "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1", token);
        await using (var lease = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token))
        {
            foreach (string table in Tables) await RemoveDigestsAsync(db, table, token);
            await Check.ThrowsAsync<InvalidOperationException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId));
            foreach (string table in Tables) Check.Equal(0, await DigestColumnCountAsync(db, table, token));
        }
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token, initial.DatabaseId);
        await RequireGeneratedColumnsAsync(db, token);
    }

    private static async Task SeedAsync(MySqlConnection db, CancellationToken token)
    {
        await ExecuteAsync(db, """
            INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
                VALUES(1,'local',0,'Receipt','receipt',0,1,1,9,'{"Values":{}}',REPEAT('A',64),38,1,450,234,5,0,100);
            """, token);
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(1,@base); INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,1,@append)";
        command.Parameters.Add("@base", MySqlDbType.LongBlob).Value = BaseBytes;
        command.Parameters.Add("@append", MySqlDbType.LongBlob).Value = AppendBytes;
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task CheckDigestsAsync(MySqlConnection db, byte[] baseBytes, byte[] appendBytes, CancellationToken token)
    {
        foreach (var (table, expected) in new[] { (Tables[0], baseBytes), (Tables[1], appendBytes) })
        {
            using var command = db.CreateCommand();
            command.CommandText = $"SELECT receipts_json,receipts_length,receipts_sha256 FROM {table} WHERE character_id=1";
            await using var reader = await command.ExecuteReaderAsync(token);
            Check.True(await reader.ReadAsync(token));
            Check.Bytes(expected, reader.GetFieldValue<byte[]>(0));
            Check.Equal((ulong)expected.Length, reader.GetUInt64(1));
            Check.Bytes(SHA256.HashData(expected), reader.GetFieldValue<byte[]>(2));
            Check.True(!await reader.ReadAsync(token));
        }
    }

    private static async Task RequireGeneratedColumnsAsync(MySqlConnection db, CancellationToken token)
    {
        foreach (string table in Tables)
        {
            Check.Equal(2, await DigestColumnCountAsync(db, table, token));
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COLUMN_NAME,COLUMN_TYPE,EXTRA FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME IN ('receipts_length','receipts_sha256') ORDER BY ORDINAL_POSITION";
            command.Parameters.AddWithValue("@table", table);
            await using var reader = await command.ExecuteReaderAsync(token);
            Check.True(await reader.ReadAsync(token));
            Check.Equal("receipts_length", reader.GetString(0));
            Check.Equal("bigint unsigned", reader.GetString(1));
            Check.Equal("STORED GENERATED", reader.GetString(2));
            Check.True(await reader.ReadAsync(token));
            Check.Equal("receipts_sha256", reader.GetString(0));
            Check.Equal("binary(32)", reader.GetString(1));
            Check.Equal("STORED GENERATED", reader.GetString(2));
        }
    }

    private static async Task<int> DigestColumnCountAsync(MySqlConnection db, string table, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME IN ('receipts_length','receipts_sha256')";
        command.Parameters.AddWithValue("@table", table);
        return Convert.ToInt32(await command.ExecuteScalarAsync(token));
    }

    private static async Task RemoveDigestsAsync(MySqlConnection db, string table, CancellationToken token)
    {
        using (var marker = db.CreateCommand())
        {
            marker.CommandText = "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_character_receipts' AND COLUMN_NAME='generation_format'";
            if (Convert.ToInt32(await marker.ExecuteScalarAsync(token)) != 0)
                await ExecuteAsync(db, "ALTER TABLE local_character_receipts DROP CHECK local_character_receipts_chk_3, DROP COLUMN generation_format", token);
        }
        if (table == "local_character_receipt_appends")
        {
            await ExecuteAsync(db, "DROP TRIGGER IF EXISTS next_receipt_append_identity", token);
            using var identity = db.CreateCommand();
            identity.CommandText = "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_character_receipt_appends' AND COLUMN_NAME='insert_generation'";
            if (Convert.ToInt32(await identity.ExecuteScalarAsync(token)) != 0)
                await ExecuteAsync(db, "ALTER TABLE local_character_receipt_appends DROP COLUMN insert_generation", token);
        }
        if (await DigestColumnCountAsync(db, table, token) != 0)
            await ExecuteAsync(db, $"ALTER TABLE {table} DROP COLUMN receipts_sha256, DROP COLUMN receipts_length", token);
    }

    private static async Task ExecuteAsync(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
