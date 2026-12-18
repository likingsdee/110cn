using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlReleaseInitializationTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL release initializes an empty roster and one million CERA then verifies an exact read-only replay", FreshAndReplay);
        yield return ("MySQL release refuses nonempty and imported targets without touching their wallet or ledger", RefuseNonFresh);
        yield return ("MySQL release refuses wrong identity lock contention cancellation and an active spent wallet", RefuseIdentityAndActive);
        yield return ("MySQL release refuses a changed initialization marker", RefuseChangedMarker);
        yield return ("MySQL release rolls back every seed row when the final validation write fails", Rollback);
        yield return ("Host prepares and initializes only the configured new MySQL release database", Command);
        yield return ("MySQL fresh cloud activation admits the first writer and restart while rejecting consumed replay", FreshCloudActivation);
        yield return ("MySQL fresh cloud activation rejects player rows and imported targets", FreshCloudRefusesPlayers);
        yield return ("MySQL fresh cloud preparation rejects nonempty and legacy schemas before altering existing objects", FreshCloudPreparationGuard);
        yield return ("Host cloud initialization activates a fresh database preserves settings and admits its first writer", CloudCommand);
        yield return ("MySQL unified authentication keeps credentials through first game writer and restart with fenced writes", UnifiedAuthenticationLifecycle);
        yield return ("MySQL stopped authentication module extension preserves populated game data and is idempotent", AuthenticationModuleExtension);
        yield return ("MySQL authentication module extension rebinds a pristine first-writer marker", AuthenticationBeforeFirstWriter);
        yield return ("MySQL authentication extension rejects malformed metadata before changing published V1 tables", AuthenticationPreflight);
        yield return ("Host upgrades a used V2 cloud-auth database to V3 preserving credentials character wallet and published identity", ActiveAuthenticationV3Upgrade);
        yield return ("MySQL authentication extension upgrades published V1 game data to V3", () => LegacyAuthenticationV3Upgrade(1,false));
        yield return ("MySQL authentication extension upgrades published V2 game data to V3", () => LegacyAuthenticationV3Upgrade(2,false));
        yield return ("MySQL authentication replay upgrades published V2 cloud data to V3 without changing MIDs", () => LegacyAuthenticationV3Upgrade(2,true));
    }

    private static async Task<MySqlStorageState> CreateLegacyAuthenticationFixture(MySqlTestDatabase fixture,int version,bool authentication)
    {
        Guid id=Guid.NewGuid();
        await using var db=await fixture.Factory.OpenAsync(default);
        var legacy=version==1?MySqlSchemaDefinition.LocalEntryV1:MySqlSchemaDefinition.CloudAccountsV2;
        foreach(var table in new[]{MySqlSchemaMigrations.StateTable,MySqlSchemaMigrations.ImportLedgerTable}
            .Concat(MySqlSchemaDefinition.ForModule("foundation"))
            .Concat(legacy))
            await Execute(db,table.CreateSql,default);
        if(authentication)await Execute(db,CloudAccountSchema.CreateSql,default);
        // The historical account definitions reuse the generation-marked receipt
        // tables. Their complete guards must exist before testing account upgrades.
        await Execute(db,"CREATE TRIGGER next_fate_exchange_no_update BEFORE UPDATE ON local_fate_exchange_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are immutable'",default);
        await Execute(db,"CREATE TRIGGER next_fate_exchange_no_delete BEFORE DELETE ON local_fate_exchange_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are permanent'",default);
        foreach(var table in new[]{(Name:"local_character_receipts",Prefix:"base"),(Name:"local_character_receipt_appends",Prefix:"append")})
        foreach(string operation in new[]{"INSERT","UPDATE","DELETE"})
        {
            string Reset(string row)=>$"INSERT INTO local_character_receipt_generations(character_id,receipt_generation,prefix_generation) VALUES({row}.character_id,RANDOM_BYTES(32),RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)"+
                (table.Prefix=="append"&&operation=="INSERT"?"":",prefix_generation=RANDOM_BYTES(32)");
            string statement=operation=="UPDATE"?$"BEGIN {Reset("OLD")}; {Reset("NEW")}; END":Reset(operation=="DELETE"?"OLD":"NEW");
            await Execute(db,$"CREATE TRIGGER next_receipt_{table.Prefix}_{operation.ToLowerInvariant()} AFTER {operation} ON {table.Name} FOR EACH ROW {statement}",default);
        }
        await Execute(db,"CREATE TRIGGER next_receipt_append_identity BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SET NEW.insert_generation=RANDOM_BYTES(32)",default);
        await Execute(db,"""
            INSERT INTO local_entry_accounts(account,phase,cera,asset_revision) VALUES('local',5,123456,7);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',7);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gold,coin)
                VALUES(7,'local',0,'Legacy','LEGACY',0,100,1,6,'{"Values":{"Hp":250}}',REPEAT('A',64),38,1,450,234,5,0,0,7654,10);
            INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(7,'{}');
            """,default);
        using(var state=db.CreateCommand())
        {
            state.CommandText="""
                INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,writer_connection,write_admission_opened)
                VALUES(1,1,@id,@modules,'Active',5,123456,1)
                """;
            state.Parameters.AddWithValue("@id",id.ToByteArray());state.Parameters.AddWithValue("@modules",authentication?CloudAccountSchema.Manifest:MySqlReleaseInitialization.Manifest);
            await state.ExecuteNonQueryAsync();
        }
        if(authentication)await Execute(db,"""
            INSERT INTO accounts(account_mid,account,password_salt,password_hash,iterations,created_utc)
                VALUES(7,'legacy_user',REPEAT(0x01,32),REPEAT(0x02,32),600000,'2026-01-01 00:00:00.000000')
            """,default);
        foreach(string name in new[]{"local_entry_accounts","local_entry_characters"})
            await MySqlSchemaValidator.ValidateTableAsync(db,legacy.Single(table=>table.Name==name),default);
        return (await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!;
    }

    private static async Task AssertLegacyAuthenticationFacts(MySqlTestDatabase fixture,MySqlStorageState expected,bool credentials)
    {
        await using var db=await fixture.Factory.OpenAsync(default);
        Check.Equal(expected,await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,CloudAccountSchema.Manifest,default);
        Check.Equal(123456L,await Number(db,"SELECT cera FROM local_entry_accounts WHERE account='local'",default));
        Check.Equal(7L,await Number(db,"SELECT asset_revision FROM local_entry_accounts WHERE account='local'",default));
        Check.Equal(1L,await Number(db,"SELECT COUNT(*) FROM local_entry_characters WHERE id=7 AND name='Legacy' AND revision=6 AND gold=7654 AND coin=10",default));
        Check.Equal(7L,await Number(db,"SELECT high_water FROM local_character_id_sequence WHERE account='local'",default));
        Check.Equal(0L,await Number(db,"SELECT mileage+mileage_by_cashshop+today_mileage+summer2021_mask+summer2021_chance+summer2021_claimed+background_group+background_id FROM local_entry_accounts WHERE account='local'",default));
        Check.Bytes("[]"u8.ToArray(),(byte[])(await Scalar(db,"SELECT backgrounds_json FROM local_entry_accounts WHERE account='local'",default))!);
        Check.Equal(credentials?1L:0L,await Number(db,"SELECT COUNT(*) FROM accounts",default));
        if(credentials)
        {
            Check.Equal(7L,await Number(db,"SELECT account_mid FROM accounts WHERE account='legacy_user'",default));
            Check.Bytes(Enumerable.Repeat((byte)1,32).ToArray(),(byte[])(await Scalar(db,"SELECT password_salt FROM accounts WHERE account_mid=7",default))!);
            Check.Bytes(Enumerable.Repeat((byte)2,32).ToArray(),(byte[])(await Scalar(db,"SELECT password_hash FROM accounts WHERE account_mid=7",default))!);
        }
    }

    private static async Task LegacyAuthenticationV3Upgrade(int version,bool authentication)
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var original=await CreateLegacyAuthenticationFixture(fixture,version,authentication);
        var extended=await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory,original.DatabaseId,default);
        Check.Equal(original with{Modules=CloudAccountSchema.Manifest},extended);
        await AssertLegacyAuthenticationFacts(fixture,extended,authentication);
        await using(var facts=await fixture.Factory.OpenAsync(default))
            await Execute(facts,"""
                UPDATE local_entry_accounts SET mileage=321,mileage_by_cashshop=20,today_mileage=7,
                    summer2021_mask=2,summer2021_chance=1,
                    backgrounds_json='[{"Group":1,"Id":3,"ExpiresAt":0}]',background_group=1,background_id=3
                    WHERE account='local'
                """,default);
        Check.Equal(extended,await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory,original.DatabaseId,default));
        await using var writer=await MySqlWriteLease.AcquireAsync(fixture.Factory,original.DatabaseId,default,expectedModules:CloudAccountSchema.Manifest);
        Check.Equal(6L,writer.Generation);
        var store=new MySqlStateStore(writer);using var login=await store.PrepareLoginAsync(Guid.NewGuid(),default);login.Commit();
        Check.Equal("Legacy",login.Proposed.Characters.Single().Name);Check.Equal(123456L,login.Proposed.Cera);
        Check.Equal(new Serve100.Game.LocalMileageWallet(321,20,7),login.Proposed.Mileage);
        Check.Equal(new Serve100.Game.LocalMidsummer2021State(2,1,false),login.Proposed.Summer2021);
        Check.Equal(new Serve100.Game.LocalBackgroundEntitlement(1,3,0),login.Proposed.Backgrounds.Owned.Single());
        Check.Equal((byte)1,login.Proposed.Backgrounds.SelectedGroup);Check.Equal((ushort)3,login.Proposed.Backgrounds.SelectedId);
    }

    private static async Task ActiveAuthenticationV3Upgrade()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var original=await CreateLegacyAuthenticationFixture(fixture,2,true);
        var(secret,_,_)=await MySqlTestDatabase.LoadProfileAsync();const string variable="S9A1_MYSQL_CLOUD_UPGRADE_FIXTURE";
        string? previous=Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable,new MySqlConnectionStringBuilder(secret){Database=fixture.Schema}.ConnectionString);
        string root=Path.Combine(Program.Work,"mysql-cloud-v2-upgrade",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(root,"config"));
        try
        {
            string config=Path.Combine(root,"config","server.json");
            async Task Configure(Guid id)=>await File.WriteAllTextAsync(config,JsonSerializer.Serialize(new{Storage=new{Provider="MySql",MySql=new
                {Database=fixture.Schema,ServerUuid=fixture.Factory.ServerUuid,DatabaseId=id,MaintenanceConnectionStringEnvironmentVariable=variable}}}));
            await Configure(Guid.NewGuid());Check.Equal(1,await Host.Program.Main(["--root",root,"--upgrade-local-database"]));
            await using(var check=await fixture.Factory.OpenAsync(default))
                await MySqlSchemaValidator.ValidateTableAsync(check,MySqlSchemaDefinition.CloudAccountsV2.Single(table=>table.Name=="local_entry_accounts"),default);
            await Configure(original.DatabaseId);
            await using(var holder=await fixture.Factory.OpenAsync(default,dedicated:true))
            {
                await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(holder,MySqlSchemaMigrations.LockName(fixture.Factory),default);
                Check.Equal(1,await Host.Program.Main(["--root",root,"--upgrade-local-database"]));
                await MySqlSchemaValidator.ValidateTableAsync(holder,MySqlSchemaDefinition.CloudAccountsV2.Single(table=>table.Name=="local_entry_accounts"),default);
            }
            string unchanged=await File.ReadAllTextAsync(config);
            Check.Equal(0,await Host.Program.Main(["--root",root,"--upgrade-local-database"]));
            Check.Equal(unchanged,await File.ReadAllTextAsync(config));await AssertLegacyAuthenticationFacts(fixture,original,true);
            Check.Equal(0,await Host.Program.Main(["--root",root,"--upgrade-cloud-database"]));
            await AssertLegacyAuthenticationFacts(fixture,original,true);
            await using var writer=await MySqlWriteLease.AcquireAsync(fixture.Factory,original.DatabaseId,default,expectedModules:CloudAccountSchema.Manifest);
            Check.Equal(6L,writer.Generation);
        }
        finally{Environment.SetEnvironmentVariable(variable,previous);}
    }

    private static async Task UnifiedAuthenticationLifecycle()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,
            CloudAccountSchema.Manifest.Split(','), default, freshCloudOnly: true);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default, CloudAccountSchema.Manifest);
        await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default, CloudAccountSchema.Manifest);
        await using var connection = await fixture.Factory.OpenAsync(default);
        using var credential = connection.CreateCommand();
        credential.CommandText = """
            INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc)
            VALUES('before_host',REPEAT(0x01,32),REPEAT(0x02,32),600000,UTC_TIMESTAMP(6))
            """;
        await credential.ExecuteNonQueryAsync();
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(connection, CloudAccountSchema.Manifest, default);
        Check.True(CloudAccountSchema.Manifest.Split(',').SelectMany(MySqlSchemaDefinition.ForModule)
            .Any(table => table.Name == CloudAccountSchema.TableName));
        var identity = await MySqlCloudAccountAccess.ValidateAsync(connection, default);
        Check.Equal(prepared.DatabaseId, identity.DatabaseId);
        await using (var transaction = await connection.BeginTransactionAsync())
            await Check.ThrowsAsync<InvalidOperationException>(() => MySqlCloudAccountAccess.RequireWriteAsync(connection,
                transaction, prepared.DatabaseId, default));
        await using (var writer = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default,
            expectedModules: CloudAccountSchema.Manifest))
        {
            Check.Equal(2L, writer.Generation);
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await MySqlCloudAccountAccess.RequireWriteAsync(connection, transaction, prepared.DatabaseId, default);
                using var insert = new MySqlCommand("""
                    INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc)
                    VALUES('with_host',REPEAT(0x03,32),REPEAT(0x04,32),600000,UTC_TIMESTAMP(6))
                    """, connection, transaction);
                await insert.ExecuteNonQueryAsync();
                await MySqlCloudAccountAccess.RequireWriteAsync(connection, transaction, prepared.DatabaseId, default);
                await transaction.CommitAsync();
            }
            var directory = await new MySqlCharacterDirectory(fixture.Factory, prepared.DatabaseId).ReadAsync(default);
            Check.Equal(CharacterDirectoryStatus.Ready, directory.Status);
        }
        await using (var transaction = await connection.BeginTransactionAsync())
            await Check.ThrowsAsync<InvalidOperationException>(() => MySqlCloudAccountAccess.RequireWriteAsync(connection,
                transaction, prepared.DatabaseId, default));
        await using var restarted = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default,
            expectedModules: CloudAccountSchema.Manifest);
        Check.Equal(3L, restarted.Generation);
        Check.Equal(2L, await Number(connection, "SELECT COUNT(*) FROM accounts", default));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(connection, CloudAccountSchema.Manifest, default);
    }

    private static async Task AuthenticationModuleExtension()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var prepared = await Prepare(fixture, default);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default);
        await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default);
        Guid owner = Guid.NewGuid();
        long epoch;
        await using (var writer = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default))
        {
            var store = new MySqlStateStore(writer);
            var account = await MySqlLocalEntryTests.Roster(store, owner);
            var template = new Serve100.Game.LocalCharacterTemplate(0,
                new Serve100.Game.LocalCharacterStats(System.Collections.Immutable.ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), new string('a', 64));
            account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "保留角色", template, 100, default));
            epoch = account.Epoch;
            await Check.ThrowsAsync<InvalidOperationException>(() =>
                MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory, prepared.DatabaseId, default));
        }
        var extended = await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory, prepared.DatabaseId, default);
        Check.Equal(CloudAccountSchema.Manifest, extended.Modules);
        Check.Equal(2L, extended.WriterGeneration);
        Check.Equal(extended, await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory, prepared.DatabaseId, default));
        await using var restarted = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default,
            expectedModules: CloudAccountSchema.Manifest);
        var saved = await new MySqlStateStore(restarted).ReadLocalEntryAsync(owner, epoch, default);
        Check.Equal("保留角色", saved.Characters.Single().Name);
        Check.Equal(1_000_000L, saved.Cera);
        await using var connection = await fixture.Factory.OpenAsync(default);
        Check.Equal(0L, await Number(connection, "SELECT COUNT(*) FROM accounts", default));
    }

    private static async Task AuthenticationBeforeFirstWriter()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var prepared = await Prepare(fixture, default);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default);
        await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default);
        var extended = await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory, prepared.DatabaseId, default);
        Check.Equal(1L, extended.WriterGeneration);
        Check.Equal(CloudAccountSchema.Manifest, extended.Modules);
        await using var first = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default,
            expectedModules: CloudAccountSchema.Manifest);
        Check.Equal(2L, first.Generation);
    }

    private static async Task AuthenticationPreflight()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        Guid databaseId = Guid.NewGuid();
        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        foreach (var table in new[] { MySqlSchemaMigrations.StateTable, MySqlSchemaMigrations.ImportLedgerTable }
            .Concat(MySqlSchemaDefinition.ForModule("foundation")).Concat(MySqlSchemaDefinition.LocalEntryV1))
        {
            sql.CommandText = table.CreateSql;
            await sql.ExecuteNonQueryAsync();
        }
        sql.CommandText = """
            INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
            VALUES(1,1,@id,'local-entry,foundation','SchemaReady',0,0)
            """;
        sql.Parameters.AddWithValue("@id", databaseId.ToByteArray());
        await sql.ExecuteNonQueryAsync();
        await RejectUnchangedAsync();
        sql.CommandText = """
            UPDATE s9a1_storage_state SET modules='foundation,local-entry' WHERE singleton=1;
            ALTER TABLE foundation_key_buckets ADD unexpected bigint NULL
            """;
        await sql.ExecuteNonQueryAsync();
        await RejectUnchangedAsync();
        sql.CommandText = "ALTER TABLE foundation_key_buckets DROP COLUMN unexpected";
        await sql.ExecuteNonQueryAsync();
        // All table shapes now match. Missing immutable-history guards must still
        // reject the extension before either published V1 table is altered.
        await RejectUnchangedAsync();

        await using (var cloud = await MySqlTestDatabase.CreateAsync())
        {
            var prepared = await Prepare(cloud, default);
            await using var existing = await cloud.Factory.OpenAsync(default);
            using var saved = existing.CreateCommand();
            saved.CommandText = "INSERT INTO local_entry_accounts(account,phase,cera) VALUES('cloud:1',5,91)";
            await saved.ExecuteNonQueryAsync();
            await Check.ThrowsAsync<InvalidDataException>(() =>
                MySqlSchemaMigrations.EnableCloudAuthenticationAsync(cloud.Factory, prepared.DatabaseId, default));
            Check.Equal(91L, await Number(existing, "SELECT cera FROM local_entry_accounts WHERE account='cloud:1'", default));
            Check.True(!(await MySqlSchemaValidator.ReadTablesAsync(existing, default)).ContainsKey(CloudAccountSchema.TableName));
            Check.Equal(MySqlReleaseInitialization.Manifest,
                (await MySqlSchemaMigrations.ReadStateAsync(existing, null, "", default))!.Modules);
        }

        async Task RejectUnchangedAsync()
        {
            await Check.ThrowsAsync<InvalidDataException>(() =>
                MySqlSchemaMigrations.EnableCloudAuthenticationAsync(fixture.Factory, databaseId, default));
            foreach (string name in new[] { "local_entry_accounts", "local_entry_characters" })
                await MySqlSchemaValidator.ValidateTableAsync(db,
                    MySqlSchemaDefinition.LocalEntryV1.Single(table => table.Name == name), default);
            Check.True(!(await MySqlSchemaValidator.ReadTablesAsync(db, default)).ContainsKey(CloudAccountSchema.TableName));
            Check.Equal(0L, await Number(db, "SELECT writer_generation FROM s9a1_storage_state", default));
        }
    }

    private static async Task FreshCloudActivation()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var prepared = await Prepare(fixture, default);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default);
        var activated = await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default);
        Check.Equal(1L, activated.WriterGeneration);
        Check.Equal("storage-activation/cloud-fresh-v1", activated.Policy);
        Check.True(!activated.Replayed);
        var replay = await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default);
        Check.True(replay.Replayed);
        Check.Equal(activated.ActivationMarkerSha256, replay.ActivationMarkerSha256);
        await using (var first = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default))
        {
            Check.Equal(2L, first.Generation);
            var store = new MySqlStateStore(first);
            await store.InitializeLocalEntryAsync(default);
            using var login = await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:33", default);
            login.Commit();
            Check.Equal("cloud:33", login.Proposed.Account);
        }
        await Check.ThrowsAsync<InvalidDataException>(async () =>
            await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default));
        await using var restarted = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, default);
        Check.Equal(3L, restarted.Generation);
    }

    private static async Task FreshCloudRefusesPlayers()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var prepared = await Prepare(fixture, default);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default);
        await using var db = await fixture.Factory.OpenAsync(default);
        using var change = db.CreateCommand();
        change.CommandText = "INSERT INTO local_entry_accounts(account,phase) VALUES('cloud:1',5)";
        await change.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
            await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default));
        change.CommandText = "DELETE FROM local_entry_accounts WHERE account='cloud:1'; INSERT INTO s9a1_import_ledger(batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count) VALUES(0,REPEAT(0x01,32),REPEAT(0x02,32),'local_entry_accounts',REPEAT(0x03,32),1)";
        await change.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
            await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default));
        Check.Equal(MySqlStoragePhase.Validated, (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", default))!.Phase);
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM s9a1_import_ledger", default));
    }

    private static async Task FreshCloudPreparationGuard()
    {
        await using (var fixture = await MySqlTestDatabase.CreateAsync())
        {
            var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,
                ["foundation", "local-entry"], default, freshCloudOnly: true);
            await using var db = await fixture.Factory.OpenAsync(default);
            using var sql = db.CreateCommand();
            sql.CommandText = "INSERT INTO local_entry_accounts(account,phase,cera) VALUES('cloud:9',5,17)";
            await sql.ExecuteNonQueryAsync();
            await Check.ThrowsAsync<InvalidDataException>(async () =>
                await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default,
                    prepared.DatabaseId, freshCloudOnly: true));
            Check.Equal(17L, await Number(db, "SELECT cera FROM local_entry_accounts WHERE account='cloud:9'", default));
            sql.CommandText = "DELETE FROM local_entry_accounts WHERE account='cloud:9'";
            await sql.ExecuteNonQueryAsync();
            await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, default);
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default,
                prepared.DatabaseId, freshCloudOnly: true);
            await MySqlStorageActivation.ActivateFreshCloudAsync(fixture.Factory, prepared.DatabaseId, default);
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default,
                prepared.DatabaseId, freshCloudOnly: true);
        }
        await using (var legacy = await MySqlTestDatabase.CreateAsync())
        {
            await using var db = await legacy.Factory.OpenAsync(default);
            using var sql = db.CreateCommand();
            foreach (var table in new[] { MySqlSchemaMigrations.StateTable,
                MySqlSchemaDefinition.LocalEntryV1.Single(table => table.Name == "local_entry_accounts") })
            {
                sql.CommandText = table.CreateSql;
                await sql.ExecuteNonQueryAsync();
            }
            sql.CommandText = """
                INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
                VALUES(1,1,@id,'foundation,local-entry','Preparing',0,0)
                """;
            sql.Parameters.AddWithValue("@id", Guid.NewGuid().ToByteArray());
            await sql.ExecuteNonQueryAsync();
            await Check.ThrowsAsync<InvalidDataException>(async () =>
                await MySqlSchemaMigrations.PrepareAsync(legacy.Factory, ["foundation", "local-entry"], default,
                    freshCloudOnly: true));
            await MySqlSchemaValidator.ValidateTableAsync(db,
                MySqlSchemaDefinition.LocalEntryV1.Single(table => table.Name == "local_entry_accounts"), default);
            Check.Equal(2, (await MySqlSchemaValidator.ReadTablesAsync(db, default)).Count);
        }
    }

    private static async Task CloudCommand()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var (connectionString, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        const string variable = "S9A1_MYSQL_CLOUD_FIXTURE_MAINTENANCE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, new MySqlConnectionStringBuilder(connectionString) { Database = fixture.Schema }.ConnectionString);
        string root = Path.Combine(Program.Work, "mysql-cloud-command", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        string localPath = Path.Combine(root, "config", "local.json");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
            {
                Storage = new
                {
                    Provider = "MySql",
                    MySql = new
                    {
                        Database = fixture.Schema,
                        ServerUuid = fixture.Factory.ServerUuid,
                        DatabaseId = "",
                        MaintenanceConnectionStringEnvironmentVariable = variable
                    }
                }
            }), token);
            await File.WriteAllTextAsync(localPath, "{\"PreservedSetting\":\"keep-me\"}", token);
            Check.Equal(0, await Host.Program.Main(["--root", root, "--initialize-cloud-database"]));
            using var configuration = JsonDocument.Parse(await File.ReadAllTextAsync(localPath, token));
            Check.Equal("keep-me", configuration.RootElement.GetProperty("PreservedSetting").GetString());
            Guid databaseId = configuration.RootElement.GetProperty("Storage").GetProperty("MySql").GetProperty("DatabaseId").GetGuid();
            Check.True(databaseId != Guid.Empty);
            Check.Equal(0, await Host.Program.Main(["--root", root, "--initialize-cloud-database"]));
            await using (var writer = await MySqlWriteLease.AcquireAsync(fixture.Factory, databaseId, token))
                Check.Equal(2L, writer.Generation);
            string saved = await File.ReadAllTextAsync(localPath, token);
            Check.Equal(1, await Host.Program.Main(["--root", root, "--initialize-cloud-database"]));
            Check.Equal(saved, await File.ReadAllTextAsync(localPath, token));
            Check.Equal(0, await Host.Program.Main(["--root", root, "--upgrade-cloud-database"]));
            Check.Equal(saved, await File.ReadAllTextAsync(localPath, token));
            Check.True(!Directory.Exists(Path.Combine(root, "runtime")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static async Task Command()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var (secret, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        const string variable = "S9A1_MYSQL_RELEASE_FIXTURE_MAINTENANCE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, new MySqlConnectionStringBuilder(secret) { Database = fixture.Schema }.ConnectionString);
        string root = Path.Combine(Program.Work, "mysql-release-command", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        try
        {
            await WriteConfig(Guid.NewGuid());
            Check.Equal(1, await Host.Program.Main(["--root", root, "--prepare-release-database"]));
            await using var db = await fixture.Factory.OpenAsync(token);
            Check.Equal(0, (await MySqlSchemaValidator.ReadTablesAsync(db, token)).Count);

            await WriteConfig(null);
            Check.Equal(0, await Host.Program.Main(["--root", root, "--prepare-release-database"]));
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
            Check.Equal(MySqlStoragePhase.SchemaReady, state!.Phase);
            Check.Equal(1, await Host.Program.Main(["--root", root, "--initialize-release-database"]));
            await WriteConfig(state.DatabaseId);
            Check.Equal(0, await Host.Program.Main(["--root", root, "--initialize-release-database"]));
            Check.Equal(0, await Host.Program.Main(["--root", root, "--initialize-release-database"]));
            Check.Equal(MySqlStoragePhase.Validated, (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!.Phase);
            Check.Equal(1_000_000L, await Number(db, "SELECT cera FROM local_entry_accounts WHERE account='local'", token));
            Check.True(!Directory.Exists(Path.Combine(root, "runtime")));
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }

        Task WriteConfig(Guid? id) => File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        {
            Storage = new
            {
                Provider = "MySql",
                MySql = new
                {
                    Database = fixture.Schema,
                    ServerUuid = fixture.Factory.ServerUuid,
                    DatabaseId = id?.ToString("D") ?? "",
                    MaintenanceConnectionStringEnvironmentVariable = variable
                }
            }
        }), token);
    }

    private static async Task FreshAndReplay()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await Prepare(fixture, token);
        var result = await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);

        Check.Equal(prepared.DatabaseId, result.DatabaseId);
        Check.Equal("local", result.Account);
        Check.Equal(1_000_000L, result.Cera);
        Check.Equal(0, result.Characters);
        Check.Equal("release-local-account/v1", result.Policy);
        Check.True(!result.Replayed);

        await using var db = await fixture.Factory.OpenAsync(token);
        Check.Equal(prepared with { Phase = MySqlStoragePhase.Validated },
            await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        Check.Equal(1L, await Number(db, """
            SELECT COUNT(*) FROM local_entry_accounts WHERE account='local' AND cera=1000000
                AND owner IS NULL AND epoch=0 AND phase=5 AND selected_id IS NULL AND asset_revision=0
            """, token));
        Check.Equal(0L, await Number(db, "SELECT COUNT(*) FROM local_entry_characters", token));
        Check.Equal(0L, await Number(db, "SELECT high_water FROM local_character_id_sequence WHERE account='local'", token));
        Check.Equal(1L, await Number(db, "SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'", token));
        Check.Equal(0L, await Number(db, "SELECT COUNT(*) FROM s9a1_import_ledger", token));
        byte[] marker = (byte[])(await Scalar(db, """
            SELECT value FROM foundation_state
            WHERE key_hash=UNHEX(SHA2('release-local-account/mysql-v1',256)) AND ordinal=1
                AND `key`='release-local-account/mysql-v1'
            """, token))!;
        using (var receipt = JsonDocument.Parse(marker))
        {
            var root = receipt.RootElement;
            Check.Equal(prepared.DatabaseId, root.GetProperty("DatabaseId").GetGuid());
            Check.Equal("release-local-account/v1", root.GetProperty("Policy").GetString());
            Check.Equal(1_000_000L, root.GetProperty("Cera").GetInt64());
            Check.Equal(0, root.GetProperty("Characters").GetInt32());
            Check.Equal(0, root.GetProperty("CharacterHighWater").GetInt32());
            Check.Equal(1, root.GetProperty("NextPetSerial").GetInt32());
        }
        Check.Equal(Convert.ToHexString(SHA256.HashData(marker)), result.MarkerSha256);

        await Execute(db, """
            CREATE TRIGGER forbid_replay BEFORE UPDATE ON s9a1_storage_state FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='release replay changed storage state'
            """, token);
        var replay = await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);
        Check.Equal(result with { Replayed = true }, replay);
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM foundation_state", token));
        await Check.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var invalid = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, token);
        });
    }

    private static async Task RefuseNonFresh()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await Prepare(fixture, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, "INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,123456)", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
        Check.Equal(123456L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
        Check.Equal(prepared, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));

        // The v1 SQLite seed receipt can be present in imported Foundation data.
        // It is a distinct record from the native release initializer's marker.
        await Execute(db, """
            INSERT INTO foundation_key_buckets VALUES(UNHEX(SHA2('release-local-account/v1',256)));
            INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`)
                VALUES(UNHEX(SHA2('release-local-account/v1',256)),1,'release-local-account/v1','{"Cera":1000000}');
            INSERT INTO s9a1_import_ledger(batch_no,migration_id,source_sha256,table_name,payload_sha256,row_count)
                VALUES(0,UNHEX(REPEAT('01',32)),UNHEX(REPEAT('02',32)),'foundation_state',UNHEX(REPEAT('03',32)),1);
            UPDATE s9a1_storage_state SET phase='Validated' WHERE singleton=1
            """, token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
        Check.Equal(123456L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM s9a1_import_ledger", token));
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM foundation_state", token));
    }

    private static async Task RefuseIdentityAndActive()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await Prepare(fixture, token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, Guid.NewGuid(), token));
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(
                () => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, canceled.Token));
        }
        await using (var holder = await fixture.Factory.OpenAsync(token, dedicated: true))
        {
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(holder, MySqlSchemaMigrations.LockName(fixture.Factory), token);
            await Check.ThrowsAsync<InvalidOperationException>(
                () => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
            Check.Equal(0L, await Number(holder, "SELECT COUNT(*) FROM local_entry_accounts", token));
            Check.Equal(0L, await Number(holder, "SELECT COUNT(*) FROM foundation_state", token));
        }

        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1;
            UPDATE local_entry_accounts SET cera=123456,asset_revision=7 WHERE account='local';
            """, token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
        Check.Equal(123456L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
        Check.Equal(7L, await Number(db, "SELECT asset_revision FROM local_entry_accounts", token));
        Check.Equal(1L, await Number(db, "SELECT COUNT(*) FROM foundation_state", token));
    }

    private static async Task RefuseChangedMarker()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await Prepare(fixture, token);
        await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, "UPDATE foundation_state SET value='{}'", token);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
        Check.Equal(1_000_000L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
        Check.Bytes("{}"u8.ToArray(), (byte[])(await Scalar(db, "SELECT value FROM foundation_state", token))!);
    }

    private static async Task Rollback()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await Prepare(fixture, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            CREATE TRIGGER fail_release_validation BEFORE UPDATE ON s9a1_storage_state FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic release validation fault'
            """, token);
        await Check.ThrowsAsync<MySqlException>(() => MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token));
        Check.Equal(prepared, await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token));
        foreach (string table in new[] { "local_entry_accounts", "local_character_id_sequence", "local_asset_sequences",
            "foundation_key_buckets", "foundation_state", "s9a1_import_ledger" })
            Check.Equal(0L, await Number(db, $"SELECT COUNT(*) FROM {table}", token));

        await Execute(db, "DROP TRIGGER fail_release_validation", token);
        var result = await MySqlReleaseInitialization.InitializeAsync(fixture.Factory, prepared.DatabaseId, token);
        Check.True(!result.Replayed);
        Check.Equal(1_000_000L, await Number(db, "SELECT cera FROM local_entry_accounts", token));
    }

    private static Task<MySqlStorageState> Prepare(MySqlTestDatabase fixture, CancellationToken token)
        => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);

    private static async Task Execute(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<object?> Scalar(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(token);
    }

    private static async Task<long> Number(MySqlConnection db, string sql, CancellationToken token)
        => Convert.ToInt64(await Scalar(db, sql, token));
}
