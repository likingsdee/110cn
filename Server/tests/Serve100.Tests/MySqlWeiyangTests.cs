using System.Text;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlWeiyangTests
{
    private static readonly string[] Modules = ["foundation", "local-entry"];

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Host upgrades current active cloud schema to Weiyang preserving typed title and nonempty generated receipt history", CurrentActiveSchema);
        yield return ("MySQL Weiyang upgrades published V2 while preserving UID core profile attributes and owners", UpgradePublishedV2);
        yield return ("MySQL Weiyang resumes either individually upgraded inventory table", ResumeEitherTable);
        yield return ("MySQL Weiyang rejects inventory schema drift", RejectDrift);
        yield return ("MySQL Weiyang fresh canonical schema enforces ownership and shared compass positions", FreshSchema);
        yield return ("MySQL V3 cloud authentication upgrades exact old inventories and preserves mileage backgrounds credentials and MID", V3Authentication);
    }

    private static async Task UpgradePublishedV2()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        Guid identity = await CreatePreWeiyang(fixture,legacyV2:true);
        await using var db = await fixture.Factory.OpenAsync(default);
        string[] before = await ReadPayloads(db);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, Modules, default, identity);
        Check.Equal(identity, state.DatabaseId);
        Check.Equal(MySqlStoragePhase.SchemaReady, state.Phase);
        Check.True(Enumerable.SequenceEqual(before, await ReadPayloads(db)), "Migration changed existing binary payloads or ownership.");
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, default);
        // Retry after schema readiness must be a read-compatible, idempotent preparation.
        var retry = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, Modules, default, identity);
        Check.Equal(state, retry);
        Check.True(Enumerable.SequenceEqual(before, await ReadPayloads(db)));
        await CheckNewInventoryRules(db);
    }

    private static async Task ResumeEitherTable()
    {
        foreach (string upgraded in new[] { "local_item_assets", "local_asset_position_registry" })
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync();
            Guid identity = await CreatePreWeiyang(fixture, upgraded);
            await using var db = await fixture.Factory.OpenAsync(default);
            string[] before = await ReadPayloads(db);
            var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, Modules, default, identity);
            Check.Equal(identity, state.DatabaseId);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, default);
            Check.True(Enumerable.SequenceEqual(before, await ReadPayloads(db)), $"Resume after {upgraded} changed data.");
            await CheckNewInventoryRules(db);
        }
    }

    private static async Task RejectDrift()
    {
        foreach (string drifted in new[] { "local_item_assets", "local_asset_position_registry" })
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync();
            Guid identity = await CreatePreWeiyang(fixture);
            await using var db = await fixture.Factory.OpenAsync(default);
            string[] before = await ReadPayloads(db);
            await Execute(db, $"ALTER TABLE `{drifted}` ADD COLUMN unexpected_weiyang_drift INT NULL");
            string schema = await ShowCreate(db, drifted);
            await Check.ThrowsAsync<InvalidDataException>(async () =>
                await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, Modules, default, identity));
            Check.Equal(schema, await ShowCreate(db, drifted));
            Check.True(Enumerable.SequenceEqual(before, await ReadPayloads(db)), "Rejected drift changed existing payloads.");
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", default);
            Check.Equal(MySqlStoragePhase.Preparing, state!.Phase);
        }
    }

    private static async Task FreshSchema()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, Modules, default);
        await using var db = await fixture.Factory.OpenAsync(default);
        Check.Equal(MySqlStoragePhase.SchemaReady, state.Phase);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, state.Modules, default);
        foreach (var table in MySqlSchemaDefinition.ForModule("local-entry"))
            await MySqlSchemaValidator.ValidateTableAsync(db, table, default);
        await SeedPayloads(db);
        await CheckNewInventoryRules(db);
    }

    private static async Task<Guid> CreatePreWeiyang(MySqlTestDatabase fixture, string? upgraded = null,bool legacyV2=false)
    {
        Guid identity = Guid.NewGuid();
        await using var db = await fixture.Factory.OpenAsync(default);
        foreach (var table in new[] { MySqlSchemaMigrations.StateTable, MySqlSchemaMigrations.ImportLedgerTable }
            .Concat(MySqlSchemaDefinition.ForModule("foundation")).Concat(legacyV2?MySqlSchemaDefinition.CloudAccountsV2:MySqlSchemaDefinition.PreWeiyangLocalEntry))
        {
            var selected = table.Name == upgraded
                ? MySqlSchemaDefinition.ForModule("local-entry").Single(current => current.Name == upgraded) : table;
            await Execute(db, selected.CreateSql);
            await MySqlSchemaValidator.ValidateTableAsync(db, selected, default);
        }
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
            VALUES(1,1,@identity,'foundation,local-entry','Preparing',17,0)
            """;
        command.Parameters.AddWithValue("@identity", identity.ToByteArray());
        await command.ExecuteNonQueryAsync();
        await SeedPayloads(db);
        return identity;
    }

    private static async Task V3Authentication()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry",CloudAccountSchema.Module],default);
        await using var db=await fixture.Factory.OpenAsync(default);
        foreach(string name in new[]{"local_item_assets","local_asset_position_registry"})
        {
            // Reconstruct the exact published pre-Weiyang containers only in
            // this empty isolated fixture; retain the complete V3/auth schema.
            await Execute(db,$"DROP TABLE `{name}`");
            await Execute(db,MySqlSchemaDefinition.PreWeiyangLocalEntry.Single(t=>t.Name==name).CreateSql);
        }
        await SeedPayloads(db);
        await Execute(db,"""
            UPDATE local_entry_accounts SET mileage=1234,mileage_by_cashshop=234,today_mileage=56,
              summer2021_mask=6,summer2021_chance=2,summer2021_claimed=1,
              backgrounds_json=X'5B7B2247726F7570223A312C224964223A3132337D5D',background_group=1,background_id=123
              WHERE account='cloud:17';
            INSERT INTO accounts(account_mid,account,password_salt,password_hash,iterations,created_utc)
              VALUES(17,'weiyang_mid17',REPEAT(X'11',32),REPEAT(X'22',32),600000,'2026-11-11 00:00:00.000000')
            """);
        async Task<string> Extra()
        {
            using var command=db.CreateCommand();command.CommandText="""
                SELECT CONCAT_WS('|',mileage,mileage_by_cashshop,today_mileage,summer2021_mask,summer2021_chance,summer2021_claimed,
                  HEX(backgrounds_json),background_group,background_id,
                  (SELECT CONCAT_WS(':',account_mid,HEX(account),HEX(password_salt),HEX(password_hash),iterations,created_utc)
                   FROM accounts WHERE account_mid=17)) FROM local_entry_accounts WHERE account='cloud:17'
                """;
            return (string)(await command.ExecuteScalarAsync())!;
        }
        string[] before=await ReadPayloads(db);string extra=await Extra();
        var migrated=await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory,state.DatabaseId,default);
        Check.Equal(state,migrated);Check.Equal(extra,await Extra());Check.True(Enumerable.SequenceEqual(before,await ReadPayloads(db)));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,migrated.Modules,default);
        Check.Equal(migrated,await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory,state.DatabaseId,default));
        Check.Equal(extra,await Extra());await CheckNewInventoryRules(db);
        await Execute(db,"ALTER TABLE local_asset_position_registry ADD COLUMN unexpected_auth_drift INT NULL");
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory,state.DatabaseId,default));
        Check.Equal(extra,await Extra());
    }

    private static async Task SeedPayloads(MySqlConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO local_entry_accounts(account,owner,epoch,phase,cera,game_options,hotkeys)
            VALUES('cloud:17',@owner,29,5,123456,@options,@hotkeys),('cloud:18',NULL,2,5,11,X'',X'');
            INSERT INTO local_entry_characters
              (id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,
               town,area,x,y,direction,state,wire_tail,gameplay_json,receipts_json)
            VALUES(317,'cloud:17',9,'weiyang',X'77656979616E67',0,100,1700000000,7,@stats,REPEAT('a',64),
                   125,1,300,280,2,0,9,@profile,@receipts);
            INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES('cloud:17',317,@instance,@template,1,0,41,@attributes,@core,@detail),
                  ('cloud:17',NULL,'00000000000000000000000000000318',X'7B7D',8,12,7,X'7B7D',@core,X'');
            INSERT INTO local_asset_position_registry(account,location,slot) VALUES('cloud:17',12,7);
            """;
        Guid uid = Guid.Parse("ea90edb6-681b-4469-a7bf-a36acbbde573");
        command.Parameters.AddWithValue("@owner", Encoding.ASCII.GetBytes("f531852e996d4ef891728e3e7ac2fb75"));
        command.Parameters.AddWithValue("@options", Enumerable.Range(0, 372).Select(i => (byte)i).ToArray());
        command.Parameters.AddWithValue("@hotkeys", Enumerable.Range(0, 1399).Select(i => (byte)(i * 3)).ToArray());
        command.Parameters.AddWithValue("@stats", Encoding.UTF8.GetBytes("{\"Hp\":12345}"));
        command.Parameters.AddWithValue("@profile", Encoding.UTF8.GetBytes("{\"opaqueProfile\":{\"name\":\"未央\",\"values\":[1,2,3]}}"));
        command.Parameters.AddWithValue("@receipts", Encoding.UTF8.GetBytes("{\"saved-receipt\":\"frozen-input\"}"));
        command.Parameters.AddWithValue("@uid", uid.ToByteArray());
        command.Parameters.AddWithValue("@instance", Encoding.ASCII.GetBytes(uid.ToString("N")));
        command.Parameters.AddWithValue("@template", Encoding.UTF8.GetBytes("{\"Id\":400410171,\"Kind\":47,\"ResourceHash\":\"old-source\"}"));
        command.Parameters.AddWithValue("@attributes", Encoding.UTF8.GetBytes("{\"OddOptions\":[{\"Type\":7,\"Value\":1234}],\"Binding\":true}"));
        command.Parameters.AddWithValue("@core", Enumerable.Range(0, 119).Select(i => (byte)(i * 7 + 3)).ToArray());
        command.Parameters.AddWithValue("@detail", Enumerable.Range(0, 337).Select(i => (byte)(i * 11 + 5)).ToArray());
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string[]> ReadPayloads(MySqlConnection db)
    {
        var rows = new List<string>();
        foreach (string sql in new[]
        {
            "SELECT CONCAT_WS('|',HEX(account),IFNULL(HEX(owner),'NULL'),epoch,phase,cera,HEX(game_options),HEX(hotkeys)) FROM local_entry_accounts ORDER BY account",
            "SELECT CONCAT_WS('|',id,HEX(account),storage_slot,HEX(name),HEX(name_key),revision,HEX(stats_json),HEX(resource_hash),town,area,x,y,HEX(gameplay_json),HEX(receipts_json)) FROM local_entry_characters ORDER BY id",
            "SELECT CONCAT_WS('|',HEX(account),IFNULL(character_id,'NULL'),HEX(instance_id),HEX(template_json),count,location,slot,HEX(attributes_json),HEX(raw119),HEX(detail),IFNULL(account_slot,'NULL')) FROM local_item_assets ORDER BY instance_id",
            "SELECT HEX(uid) FROM local_asset_uid_registry ORDER BY uid",
            "SELECT CONCAT_WS('|',HEX(account),location,slot) FROM local_asset_position_registry ORDER BY account,location,slot"
        })
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        }
        return rows.ToArray();
    }

    private static async Task CheckNewInventoryRules(MySqlConnection db)
    {
        const string insert = """
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(@account,@character,@uid,X'7B7D',1,@location,@slot,X'7B7D',REPEAT(X'5A',119),X'010203')
            """;
        async Task Insert(string account, long? character, byte location, ushort slot)
        {
            using var command = db.CreateCommand();
            command.CommandText = insert;
            command.Parameters.AddWithValue("@account", account);
            command.Parameters.AddWithValue("@character", character);
            command.Parameters.AddWithValue("@uid", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("@location", location);
            command.Parameters.AddWithValue("@slot", slot);
            await command.ExecuteNonQueryAsync();
        }
        await Insert("cloud:17", 317, 47, 0);
        await Insert("cloud:17", null, 48, 99);
        await Insert("cloud:18", null, 48, 99);
        await Check.ThrowsAsync<MySqlException>(() => Insert("cloud:17", null, 47, 1));
        await Check.ThrowsAsync<MySqlException>(() => Insert("cloud:17", 317, 48, 98));
        await Check.ThrowsAsync<MySqlException>(() => Insert("cloud:17", null, 48, 99));
        using var query = db.CreateCommand();
        query.CommandText = "SELECT account_slot FROM local_item_assets WHERE account='cloud:17' AND location=48";
        Check.Equal(99L, Convert.ToInt64(await query.ExecuteScalarAsync()));
        query.CommandText = "SELECT account_slot FROM local_item_assets WHERE account='cloud:17' AND location=47";
        Check.True(await query.ExecuteScalarAsync() is DBNull);
        await Execute(db, "INSERT INTO local_asset_position_registry(account,location,slot) VALUES('cloud:17',48,0),('cloud:17',48,99),('cloud:18',48,99)");
        foreach (string invalid in new[] { "('cloud:17',48,-1)", "('cloud:17',48,100)", "('cloud:17',47,0)", "('cloud:17',48,99)" })
            await Check.ThrowsAsync<MySqlException>(() => Execute(db, "INSERT INTO local_asset_position_registry(account,location,slot) VALUES" + invalid));
    }

    private static async Task<string> ShowCreate(MySqlConnection db, string table)
    {
        using var command = db.CreateCommand();
        command.CommandText = $"SHOW CREATE TABLE `{table}`";
        await using var reader = await command.ExecuteReaderAsync();
        Check.True(await reader.ReadAsync());
        return reader.GetString(1);
    }

    private static async Task Execute(MySqlConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
