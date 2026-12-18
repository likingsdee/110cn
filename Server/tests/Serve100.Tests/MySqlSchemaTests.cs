using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlSchemaTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL foundation, counter and adjustment baseline validates on InnoDB", Foundations);
        yield return ("MySQL schema validation rejects missing, drifted and wrong-engine tables", RejectsDrift);
        yield return ("MySQL LocalEntry baseline validates keys, ranges and original bytes", LocalEntry);
    }

    private static async Task Foundations()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var connection = await fixture.Factory.OpenAsync(token);
        foreach (string module in new[] { "foundation", "counter", "adjustment" })
        {
            foreach (var table in MySqlSchemaDefinition.ForModule(module))
            {
                await ExecuteAsync(connection, table.CreateSql, token);
                await MySqlSchemaValidator.ValidateTableAsync(connection, table, token);
            }
        }
        var catalog = await MySqlSchemaValidator.ReadTablesAsync(connection, token);
        Check.True(catalog.ContainsKey("foundation_state"));
        Check.True(catalog.ContainsKey("test_counter_commits"));
        Check.True(catalog.ContainsKey("test_adjustment_state"));
        await ExecuteAsync(connection, """
            INSERT INTO foundation_key_buckets(key_hash) VALUES(REPEAT(X'00',32));
            INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`)
            VALUES (REPEAT(X'00',32),1,X'61',X'00'),(REPEAT(X'00',32),2,X'6120',X'00'),
                   (REPEAT(X'00',32),3,REPEAT(X'62',4000),X'00')
            """, token);
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM foundation_state WHERE `key` IN (X'61',X'6120') OR LENGTH(`key`)=4000";
        Check.True(Convert.ToInt64(await count.ExecuteScalarAsync(token)) == 3);
    }

    private static async Task RejectsDrift()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var connection = await fixture.Factory.OpenAsync(token);
        var expected = new MySqlTableDefinition("shape_probe", """
            CREATE TABLE `shape_probe` (
              `id` bigint NOT NULL AUTO_INCREMENT,
              `n` bigint NOT NULL DEFAULT '0',
              PRIMARY KEY (`id`),
              CONSTRAINT `shape_probe_n` CHECK ((`n` >= 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """);

        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaValidator.ValidateTableAsync(connection, expected, token));
        await ExecuteAsync(connection, expected.CreateSql, token);
        await ExecuteAsync(connection, "INSERT INTO shape_probe(n) VALUES(0),(1)", token);
        await MySqlSchemaValidator.ValidateTableAsync(connection, expected, token);

        await ExecuteAsync(connection, "ALTER TABLE shape_probe ALTER n SET DEFAULT 3", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaValidator.ValidateTableAsync(connection, expected, token));
        await ExecuteAsync(connection, "ALTER TABLE shape_probe ALTER n SET DEFAULT 0", token);
        await ExecuteAsync(connection, "ALTER TABLE shape_probe ALTER CHECK shape_probe_n NOT ENFORCED", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaValidator.ValidateTableAsync(connection, expected, token));
        await ExecuteAsync(connection, "ALTER TABLE shape_probe ALTER CHECK shape_probe_n ENFORCED", token);
        await MySqlSchemaValidator.ValidateTableAsync(connection, expected, token);
        await ExecuteAsync(connection, "ALTER TABLE shape_probe ENGINE=MyISAM", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaValidator.ValidateTableAsync(connection, expected, token));
    }

    private static async Task LocalEntry()
    {
        var definitions = MySqlSchemaDefinition.ForModule("local-entry");
        Check.Equal(41,definitions.Count);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var connection = await fixture.Factory.OpenAsync(token);
        foreach (var table in definitions)
        {
            await ExecuteAsync(connection, table.CreateSql, token);
            await MySqlSchemaValidator.ValidateTableAsync(connection, table, token);
        }

        await ExecuteAsync(connection, "INSERT INTO local_entry_accounts(account,phase) VALUES('local',5)", token);
        await ExecuteAsync(connection, """
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
            VALUES (65535,'local',0,'ÄB',X'C38462',0,1,4294967295,9223372036854775807,
                X'7B7D',REPEAT('a',64),0,0,0,0,0,0,0,X'7B20227A223A39303037313939323534373430393933207D'),
                   (1,'local',1,'äB',X'C3A462',0,1,0,0,X'7B7D',REPEAT('a',64),0,0,0,0,0,0,0,X'7B7D')
            """, token);
        using var bytes = connection.CreateCommand();
        bytes.CommandText = "SELECT HEX(gameplay_json) FROM local_entry_characters WHERE id=65535";
        Check.True((string?)await bytes.ExecuteScalarAsync(token) == "7B20227A223A39303037313939323534373430393933207D");
        await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection,
            "UPDATE local_entry_characters SET name_key=X'C38462' WHERE id=1", token));
        await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection,
            "UPDATE local_entry_characters SET id=65536 WHERE id=1", token));
        await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection,
            "UPDATE local_entry_characters SET account='missing' WHERE id=1", token));

        await ExecuteAsync(connection, """
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES (NULL,'00000000000000000000000000000001',X'7B7D',4294967295,12,0,X'7B7D',REPEAT(X'00',119),REPEAT(X'00',65536)),
                       (NULL,'00000000000000000000000000000002',X'7B7D',1,255,0,X'7B7D',REPEAT(X'00',119),X'')
            """, token);
        await Check.ThrowsAsync<MySqlException>(() => ExecuteAsync(connection,
            "UPDATE local_item_assets SET location=12 WHERE location=255", token));
        await ExecuteAsync(connection, "DELETE FROM local_item_assets WHERE location=255", token);
        var assetTable = definitions.Single(table => table.Name == "local_item_assets");
        await ExecuteAsync(connection, "ALTER TABLE local_item_assets ADD KEY drift_item_account (account)", token);
        await ExecuteAsync(connection, "ALTER TABLE local_item_assets DROP INDEX next_item_account_slot", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaValidator.ValidateTableAsync(connection, assetTable, token));
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
