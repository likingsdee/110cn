using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class DatabaseMigrationTests
{
    private static readonly Guid Owner = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
    private static int CurrentLocal => SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Next schema new modules are versioned idempotently without enabling optional gameplay", WithFiles(NewModules));
        yield return ("Next schema independent unversioned v1 v2 v3 preserve leases characters returns and weapons", WithFiles(HistoricalUpgrade));
        yield return ("Next schema foreign future inconsistent and incomplete markers reject without changes", WithFiles(VersionRejection));
        yield return ("Next schema malformed historical columns constraints keys and partial modules reject without adoption", WithFiles(StructureRejection));
        yield return ("Next schema failed complete real DDL chain rolls back metadata rows and can retry", WithFiles(ChainRollback));
        yield return ("Next schema canceled upgrade and version gaps preserve the original database", WithFiles(CancellationAndGaps));
        yield return ("Next schema registered databases retain auxiliary indexes views and fault triggers", WithFiles(RegisteredExtensions));
        yield return ("Next schema v3 weapons become one v4 asset with exact identity and compatible offline view", WithFiles(WeaponAssetsUpgrade));
        yield return ("Next schema v4 replacement failure and custom retired-table objects preserve the v3 database", WithFiles(WeaponAssetsRollback));
        yield return ("Next schema v4 to v5 preserves raw identities revisions leases and auxiliary weapon objects", WithFiles(GameplayAssetsUpgrade));
        yield return ("Next schema v5 full DDL fault rolls back the complete v4 image before retry", WithFiles(GameplayAssetsRollback));
        yield return ("Next schema v6 allocator DDL failure preserves v5 assets and leases before retry", WithFiles(SpecialAllocatorUpgrade));
        yield return ("Next schema v7 bag capacity preserves v6 wallet mailbox receipt UID and rolls back full DDL failure", WithFiles(BagCapacityUpgrade));
        yield return ("Next schema v9 cash purchase limits preserve v8 player data roll back DDL failure and survive repeated initialization", WithFiles(CashPurchaseLimitsUpgrade));
        yield return ("Next schema v35 hotkeys preserve v34 data rollback constraints and reopen", WithFiles(HotkeysUpgrade));
        yield return ("Next schema v10 game options preserve v9 data and roll back failed DDL", WithFiles(GameOptionsUpgrade));
        yield return ("Next schema enabled local entry restores only an empty missing account and preserves existing leases", WithFiles(EmptyLocalSeed));
    }

    private static Func<Task> WithFiles(Func<CaseFiles, Task> run) => async () =>
    {
        using var files = new CaseFiles();
        await run(files);
    };

    private sealed class CaseFiles : IDisposable
    {
        private readonly ProtectedSqliteWorkspace.PrivateDirectory directory =
            ProtectedSqliteWorkspace.CreatePrivateDirectory(ProtectedSqliteWorkspace.Root, "historical-migration-");
        private readonly List<string> paths = [];

        internal string Create(string name)
        {
            if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                throw new ArgumentException("Invalid historical fixture name.", nameof(name));
            string path = Path.Combine(directory.Path, "schema-" + name + "-" + Guid.NewGuid().ToString("N") + ".db");
            using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            paths.Add(path);
            return path;
        }

        internal string Legacy(int version, bool samples = false, Func<string, string>? change = null)
        {
            string path = Create("legacy" + version);
            HistoricalLocalDatabaseFixture.Populate(path, version, samples, change);
            return path;
        }

        public void Dispose()
        {
            foreach (string path in paths)
                SealedSqliteSnapshot.DeleteUnpublishedCopy(path);
            directory.Dispose();
        }
    }

    private static SqliteConnection Open(string path) => HistoricalLocalDatabaseFixture.Open(path);
    private static void Sql(SqliteConnection db, string sql, SqliteTransaction? transaction = null)
    { using var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql; command.ExecuteNonQuery(); }
    private static void Sql(string path, string sql) { using var db = Open(path); Sql(db, sql); }
    private static long Number(string path, string sql)
    { using var db = Open(path); using var command = db.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture); }
    private static string Values(string path, string sql)
    {
        using var db = Open(path); using var command = db.CreateCommand(); command.CommandText = sql;
        using var rows = command.ExecuteReader(); var values = new List<string>();
        while (rows.Read()) values.Add(JsonSerializer.Serialize(Enumerable.Range(0, rows.FieldCount)
            .Select(index => rows.IsDBNull(index) ? null : rows.GetValue(index)).ToArray()));
        return string.Join('\n', values.Order(StringComparer.Ordinal));
    }
    private static string Image(string path)
    {
        var objects = Values(path, "SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name");
        using var db = Open(path); var tables = new List<string>();
        using (var command = db.CreateCommand())
        { command.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";
          using var rows = command.ExecuteReader(); while (rows.Read()) tables.Add(rows.GetString(0)); }
        return Number(path, "PRAGMA user_version") + "\n" + objects + "\n" + string.Join('\n', tables.Select(table =>
            table + ":" + Values(path, "SELECT * FROM \"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")));
    }
    private static string CharacterValues(string path) => Values(path,
        "SELECT id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail FROM local_entry_characters");
    private static string WeaponAssetValues(string path) => Values(path,
        "SELECT character_id,instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json,detail FROM local_weapon_assets");
    private static string LeaseValues(string path) => Values(path, "SELECT account,owner,epoch,phase,selected_id,cera FROM local_entry_accounts");
    private static long ModuleVersion(string path, string module) => Number(path, "SELECT version FROM next_schema_modules WHERE module='" + module + "'");

    private static async Task NewModules(CaseFiles files)
    {
        string path = files.Create("empty"); var store = new SqliteStateStore(path);
        await store.InitializeAsync(default);
        Check.Equal(1L, ModuleVersion(path, "foundation")); Check.Equal(1L, Number(path, "PRAGMA user_version"));
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('local_entry_accounts','test_counter_state','test_adjustment_state')"));
        await store.WriteBatchAsync([new("keep", "value")], default);
        string foundation = Image(path); await store.InitializeAsync(default); Check.Equal(foundation, Image(path));
        await Check.ThrowsAsync<InvalidDataException>(() => store.InitializeAdjustmentAsync(default)); Check.Equal(foundation, Image(path));
        await store.InitializeLocalEntryAsync(default);
        Check.Equal((long)CurrentLocal, ModuleVersion(path, "local-entry"));
        Check.Equal(1L, Number(path, "SELECT COUNT(*) FROM local_entry_accounts"));
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM next_schema_modules WHERE module IN ('counter','adjustment')"));
        string local = Image(path); await store.InitializeLocalEntryAsync(default); Check.Equal(local, Image(path));
        await store.InitializeCounterAsync(default); await store.InitializeAdjustmentAsync(default);
        Check.Equal(1L, ModuleVersion(path, "counter")); Check.Equal(1L, ModuleVersion(path, "adjustment"));
        string complete = Image(path); await store.InitializeAsync(default); await store.InitializeCounterAsync(default);
        await store.InitializeAdjustmentAsync(default); await store.InitializeLocalEntryAsync(default); Check.Equal(complete, Image(path));
    }

    private static async Task HistoricalUpgrade(CaseFiles files)
    {
        for (int version = 1; version <= 3; version++)
        {
            string path = files.Legacy(version, samples: true); string characters = CharacterValues(path), lease = LeaseValues(path);
            string counters = Values(path, "SELECT * FROM test_counter_state"), receipts = Values(path, "SELECT * FROM test_counter_commits");
            string adjustment = Values(path, "SELECT * FROM test_adjustment_state");
            string weapons = version == 3 ? Values(path, "SELECT * FROM local_equipped_weapons") : "";
            var store = new SqliteStateStore(path); await store.InitializeAsync(default);
            // Foundation registers the old local version but never claims or performs its upgrade.
            Check.Equal((long)version, ModuleVersion(path, "local-entry")); Check.Equal(lease, LeaseValues(path));
            Check.Equal((long)(version >= 2 ? 5 : 0), Number(path, "SELECT COUNT(*) FROM pragma_table_info('local_entry_characters') WHERE name GLOB 'return_*'"));
            Check.Equal(version == 3 ? 1L : 0L, Number(path, "SELECT COUNT(*) FROM sqlite_schema WHERE name='local_equipped_weapons'"));
            await store.InitializeLocalEntryAsync(default); await store.InitializeCounterAsync(default); await store.InitializeAdjustmentAsync(default);
            Check.Equal((long)CurrentLocal, ModuleVersion(path, "local-entry"));
            Check.Equal(characters, CharacterValues(path)); Check.Equal(lease, LeaseValues(path));
            Check.Equal(counters, Values(path, "SELECT * FROM test_counter_state")); Check.Equal(receipts, Values(path, "SELECT * FROM test_counter_commits"));
            Check.Equal(adjustment, Values(path, "SELECT * FROM test_adjustment_state")); Check.Equal("preserved-value", await store.ReadAsync("preserved-key", default));
            if (version == 3) Check.Equal(weapons, Values(path, "SELECT * FROM local_equipped_weapons"));
            var saved = await store.ReadLocalEntryAsync(Owner, 7, default); Check.Equal(7L, saved.Selected!.Revision);
            Check.Equal(500L, saved.Cera); Check.Equal((ushort)200, saved.Selected.Id);
            Check.Equal(version >= 2 ? new LocalTownPoint(38, 2, 500, 321, 5) : null, saved.Selected.RoomReturnPoint);
            Check.Equal(version == 3 ? Guid.Parse("ffeeddcc-bbaa-9988-7766-554433221100") : (Guid?)null, saved.Selected.Weapon?.InstanceId);
            string complete = Image(path); await new SqliteStateStore(path).InitializeLocalEntryAsync(default); Check.Equal(complete, Image(path));
        }
        string formatted = files.Legacy(1, change: sql => sql.Replace("CREATE TABLE", "create\t table", StringComparison.Ordinal)
            .Replace("AUTOINCREMENT CHECK", "AUTOINCREMENT /* real comment */ CHECK", StringComparison.Ordinal));
        await new SqliteStateStore(formatted).InitializeLocalEntryAsync(default); Check.Equal(7L, Number(formatted, "SELECT revision FROM local_entry_characters"));
    }

    private static async Task RejectUnchanged(string path, Func<SqliteStateStore, Task>? initialize = null)
    {
        string before = Image(path); var store = new SqliteStateStore(path);
        await Check.ThrowsAsync<InvalidDataException>(() => initialize == null ? store.InitializeAsync(default) : initialize(store));
        Check.Equal(before, Image(path));
    }
    private static async Task VersionRejection(CaseFiles files)
    {
        foreach (string mutation in new[]
        {
            "UPDATE next_schema_metadata SET baseline='serve100-v1'",
            "UPDATE next_schema_metadata SET version=2;PRAGMA user_version=2",
            "PRAGMA user_version=2",
            "INSERT INTO next_schema_metadata VALUES('other',1)",
            "DELETE FROM next_schema_metadata",
            "DROP TABLE next_schema_modules",
            "UPDATE next_schema_modules SET version=99 WHERE module='local-entry'",
            "UPDATE next_schema_modules SET module='unknown' WHERE module='local-entry'",
            "DELETE FROM next_schema_modules WHERE module='local-entry'",
            "DROP VIEW local_equipped_weapons",
            "DROP TRIGGER next_equipped_weapons_insert",
            "DROP TABLE local_weapon_assets",
            "ALTER TABLE local_entry_characters DROP COLUMN return_x"
        })
        {
            string path = files.Create("wrong-marker"); await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
            Sql(path, mutation); await RejectUnchanged(path);
        }
        string unmarked = files.Legacy(1); Sql(unmarked, "PRAGMA user_version=9"); await RejectUnchanged(unmarked);
        string foreign = files.Create("foreign"); Sql(foreign, "CREATE TABLE characters(id INTEGER PRIMARY KEY,state_json TEXT);INSERT INTO characters VALUES(1,'preserve')");
        await RejectUnchanged(foreign);
        string emptyFuture = files.Create("empty-future"); Sql(emptyFuture, "PRAGMA user_version=9"); await RejectUnchanged(emptyFuture);
    }

    private static async Task StructureRejection(CaseFiles files)
    {
        foreach (var (removed, replacement) in new[]
        {
            (" CHECK(id BETWEEN 1 AND 65535)", ""),
            (" CHECK(id BETWEEN 1 AND 65535)", " /* CHECK(id BETWEEN 1 AND 65535) */"),
            (" AUTOINCREMENT", ""),
            (" REFERENCES local_entry_accounts(account)", ""),
            ("CHECK(revision>=0)", "CHECK(revision>=-1)"),
            ("UNIQUE(account,storage_slot), UNIQUE(account,name_key)", "UNIQUE(account,name_key)"),
            ("name_key TEXT NOT NULL", "name_key TEXT NOT NULL COLLATE NOCASE")
        })
        {
            string path = files.Legacy(1, change: sql => sql.Replace(removed, replacement, StringComparison.Ordinal));
            await RejectUnchanged(path, store => store.InitializeLocalEntryAsync(default));
        }
        foreach (string mutation in new[]
        {
            "ALTER TABLE local_entry_characters ADD COLUMN unexpected INTEGER",
            "ALTER TABLE local_entry_characters ADD COLUMN return_town INTEGER NULL CHECK(return_town BETWEEN 0 AND 65535)",
            "DROP TABLE local_entry_characters",
            HistoricalLocalDatabaseFixture.HistoricalWeapon,
            "CREATE TABLE unrelated(value TEXT)",
            "CREATE TRIGGER unknown_writer AFTER UPDATE ON local_entry_accounts BEGIN SELECT 1;END;"
        })
        { string path = files.Legacy(1); Sql(path, mutation); await RejectUnchanged(path); }
        string missingCounter = files.Legacy(1, samples: true); Sql(missingCounter, "DROP TABLE test_counter_commits"); await RejectUnchanged(missingCounter);
        string missingForeign = files.Legacy(3); Sql(missingForeign, "PRAGMA foreign_keys=OFF;DELETE FROM local_entry_characters;PRAGMA foreign_keys=ON");
        await RejectUnchanged(missingForeign);
    }

    private static async Task ChainRollback(CaseFiles files)
    {
        foreach (bool registered in new[] { false, true })
        {
            string path = files.Legacy(1); var store = new SqliteStateStore(path);
            if (registered) await store.InitializeAsync(default);
            string before = Image(path);
            var steps = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            steps[2] = new(3, "注入DDL后的失败", (db, transaction, _) =>
            {
                Sql(db, "CREATE TABLE upgrade_probe(value INTEGER);UPDATE local_entry_characters SET revision=99", transaction);
                throw new InvalidOperationException("independent injected schema failure");
            });
            using (var db = Open(path))
                await Check.ThrowsAsync<InvalidOperationException>(() => SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, steps, default));
            Check.Equal(before, Image(path)); Check.Equal(7L, Number(path, "SELECT revision FROM local_entry_characters"));
            Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM pragma_table_info('local_entry_characters') WHERE name GLOB 'return_*'"));
            await store.InitializeLocalEntryAsync(default); Check.Equal((long)CurrentLocal, ModuleVersion(path, "local-entry"));
            Check.Equal(7L, Number(path, "SELECT revision FROM local_entry_characters"));
        }
    }

    private static async Task CancellationAndGaps(CaseFiles files)
    {
        string path = files.Legacy(1); string before = Image(path);
        using var cancel = new CancellationTokenSource();
        var steps = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray(); var actual = steps[1];
        steps[1] = actual with { Apply = async (db, transaction, token) => { await actual.Apply(db, transaction, token); cancel.Cancel(); } };
        using (var db = Open(path))
            await Check.ThrowsAsync<OperationCanceledException>(() => SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, steps, cancel.Token));
        Check.Equal(before, Image(path));
        steps = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray(); steps[1] = steps[1] with { Version = 3 };
        using (var db = Open(path))
            await Check.ThrowsAsync<InvalidOperationException>(() => SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, steps, default));
        Check.Equal(before, Image(path)); await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
    }

    private static async Task RegisteredExtensions(CaseFiles files)
    {
        string path = files.Create("extensions"); var store = new SqliteStateStore(path); await store.InitializeLocalEntryAsync(default);
        Sql(path, """
            CREATE INDEX local_position_lookup ON local_entry_characters(town,area);
            CREATE TABLE fault_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE fault_child(id INTEGER REFERENCES fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE VIEW test_projection AS SELECT account,epoch FROM local_entry_accounts;
            CREATE TRIGGER fail_test_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic injected failure');END;
            """);
        string before = Image(path); await store.InitializeLocalEntryAsync(default); Check.Equal(before, Image(path));
        Sql(path, "CREATE UNIQUE INDEX invalid_name_scope ON local_entry_characters(name)");
        await RejectUnchanged(path, value => value.InitializeLocalEntryAsync(default));
    }

    private static byte[] Raw(string path)
    {
        using var db = Open(path); using var command = db.CreateCommand();
        command.CommandText = "SELECT raw119 FROM local_weapon_assets ORDER BY instance_id";
        return (byte[])command.ExecuteScalar()!;
    }
    private static byte[] KnownRaw(uint template, uint quality, ushort durability)
    {
        var raw = new byte[119]; BinaryPrimitives.WriteUInt16LittleEndian(raw, 12);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), template); BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), quality);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), durability); return raw;
    }
    private static async Task WeaponAssetsUpgrade(CaseFiles files)
    {
        string path = files.Legacy(3), characters = CharacterValues(path), leases = LeaseValues(path);
        string old = Values(path, "SELECT * FROM local_equipped_weapons"); var store = new SqliteStateStore(path);
        await store.InitializeLocalEntryAsync(default);
        Check.Equal(old, Values(path, "SELECT * FROM local_equipped_weapons"));
        Check.Equal(characters, CharacterValues(path)); Check.Equal(leases, LeaseValues(path));
        Check.Equal(1L, Number(path, "SELECT COUNT(*) FROM local_weapon_assets WHERE location=3 AND slot=12"));
        Check.Bytes(KnownRaw(287454020, 19088743, 45), Raw(path));
        Check.Equal("[\"view\"]", Values(path, "SELECT type FROM sqlite_schema WHERE name='local_equipped_weapons'"));
        string before = Image(path); await store.InitializeLocalEntryAsync(default); Check.Equal(before, Image(path));
        // Exercise unsigned high bytes through the persisted trigger, without any application SQL function.
        Sql(path, "DELETE FROM local_equipped_weapons;INSERT INTO local_equipped_weapons VALUES(200,'00112233445566778899aabbccddeeff',4294967294,999999998,65535,65535,1,1,'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA')");
        Check.Bytes(KnownRaw(4294967294, 999999998, 65535), Raw(path));
        byte[] raw = Raw(path); raw[10] = 0xE1; raw[75] = 0xCF;
        using (var db = Open(path))
        {
            using var command = db.CreateCommand(); command.CommandText = "UPDATE local_weapon_assets SET raw119=$raw";
            command.Parameters.AddWithValue("$raw", raw); command.ExecuteNonQuery();
        }
        Sql(path, "UPDATE local_equipped_weapons SET durability=321");
        Check.Bytes(raw, Raw(path)); Check.Equal(321L, Number(path, "SELECT durability FROM local_weapon_assets"));
        foreach (string invalid in new[]
        {
            "UPDATE local_equipped_weapons SET durability=65536",
            "UPDATE local_weapon_assets SET slot=13",
            "UPDATE local_weapon_assets SET location=1",
            "UPDATE local_weapon_assets SET raw119=zeroblob(118)",
            "UPDATE local_weapon_assets SET raw119=printf('%0119d',1)",
            "INSERT INTO local_equipped_weapons SELECT * FROM local_equipped_weapons"
        })
        {
            string image = Image(path); Check.Throws<SqliteException>(() => Sql(path, invalid)); Check.Equal(image, Image(path));
        }
        Sql(path, "UPDATE local_weapon_assets SET location=0,slot=9");
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM local_equipped_weapons")); Check.Bytes(raw, Raw(path));
        Sql(path, "UPDATE local_weapon_assets SET location=3,slot=12");
        Check.Equal(1L, Number(path, "SELECT COUNT(*) FROM local_equipped_weapons"));
        Sql(path, "DELETE FROM local_equipped_weapons"); Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM local_weapon_assets"));
        Check.Equal(characters, CharacterValues(path)); Check.Equal(leases, LeaseValues(path));
    }

    private static async Task WeaponAssetsRollback(CaseFiles files)
    {
        string path = files.Legacy(3); var store = new SqliteStateStore(path); await store.InitializeAsync(default);
        string before = Image(path); var steps = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray(); var published = steps[3];
        steps[3] = published with { Apply = async (db, transaction, token) =>
        {
            await published.Apply(db, transaction, token);
            Sql(db, "UPDATE local_entry_characters SET revision=99", transaction);
            throw new InvalidOperationException("failure after copied weapon and compatibility objects");
        } };
        using (var db = Open(path))
            await Check.ThrowsAsync<InvalidOperationException>(() => SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, steps, default));
        Check.Equal(before, Image(path)); Check.Equal(3L, ModuleVersion(path, "local-entry"));
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM sqlite_schema WHERE name='local_weapon_assets'"));
        await store.InitializeLocalEntryAsync(default); Check.Equal((long)CurrentLocal, ModuleVersion(path, "local-entry"));
        foreach (string extra in new[]
        {
            "CREATE INDEX custom_weapon_lookup ON local_equipped_weapons(template_id)",
            "CREATE TRIGGER custom_weapon_policy BEFORE DELETE ON local_equipped_weapons BEGIN SELECT RAISE(ABORT,'custom behavior');END;"
        })
        {
            string legacy = files.Legacy(3); await new SqliteStateStore(legacy).InitializeAsync(default); Sql(legacy, extra);
            await RejectUnchanged(legacy, value => value.InitializeLocalEntryAsync(default));
        }
    }

    private static async Task EmptyLocalSeed(CaseFiles files)
    {
        string path = files.Legacy(3); Sql(path, "DELETE FROM local_equipped_weapons;DELETE FROM local_entry_characters;DELETE FROM local_entry_accounts");
        var store = new SqliteStateStore(path); await store.InitializeAsync(default);
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM local_entry_accounts")); Check.Equal(3L, ModuleVersion(path, "local-entry"));
        await store.InitializeLocalEntryAsync(default);
        Check.Equal("[\"local\",null,0,5,null,0]", Values(path, "SELECT account,owner,epoch,phase,selected_id,cera FROM local_entry_accounts"));
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM local_weapon_assets"));
        string before = Image(path); await store.InitializeLocalEntryAsync(default); Check.Equal(before, Image(path));
        // Registered latest schema uses the same seed policy, and foundation still does not enable it.
        Sql(path, "DELETE FROM local_entry_accounts"); await store.InitializeAsync(default);
        Check.Equal(0L, Number(path, "SELECT COUNT(*) FROM local_entry_accounts"));
        await store.InitializeLocalEntryAsync(default); Check.Equal(before, Image(path));
        string orphan = files.Legacy(3); Sql(orphan, "PRAGMA foreign_keys=OFF;DELETE FROM local_entry_accounts;PRAGMA foreign_keys=ON");
        await RejectUnchanged(orphan, value => value.InitializeLocalEntryAsync(default));
    }

    private static async Task<string> PublishedV4(CaseFiles files)
    {
        string path=files.Legacy(3);await new SqliteStateStore(path).InitializeAsync(default);
        using var db=Open(path);using var transaction=db.BeginTransaction();
        await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[3].Apply(db,transaction,default);
        Sql(db,"UPDATE next_schema_modules SET version=4 WHERE module='local-entry'",transaction);transaction.Commit();
        Check.Equal(4L,ModuleVersion(path,"local-entry"));return path;
    }
    private static async Task GameplayAssetsUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);byte[] raw=Raw(path);raw[19]=2;raw[20]=31;raw[50]=0xB7;raw[118]=0xFA;
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="UPDATE local_weapon_assets SET raw119=$raw";command.Parameters.AddWithValue("$raw",raw);command.ExecuteNonQuery();}
        Sql(path,"CREATE INDEX saved_weapon_template_lookup ON local_weapon_assets(template_id);CREATE TRIGGER saved_weapon_update_rule BEFORE UPDATE ON local_weapon_assets BEGIN SELECT 1;END;CREATE VIEW saved_weapon_projection AS SELECT instance_id,raw119 FROM local_weapon_assets;");
        string characters=CharacterValues(path),lease=LeaseValues(path),weapons=Values(path,"SELECT * FROM local_equipped_weapons");
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        Check.Equal((long)CurrentLocal,ModuleVersion(path,"local-entry"));Check.Equal(characters,CharacterValues(path));Check.Equal(lease,LeaseValues(path));
        Check.Equal(weapons,Values(path,"SELECT * FROM local_equipped_weapons"));Check.Bytes(raw,Raw(path));
        Check.Equal(2L,Number(path,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('saved_weapon_template_lookup','saved_weapon_update_rule')"));
        Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM saved_weapon_projection"));
        Check.Equal(0L,Number(path,"SELECT gold+coin FROM local_entry_characters"));
        Check.Equal(JsonSerializer.Serialize(new[]{"{\"SpecialAssets\":{\"Items\":[],\"TownDisplay\":false,\"AvatarExpansion\":96}}"}),Values(path,"SELECT gameplay_json FROM local_entry_characters"));
        Check.Equal(0L,Number(path,"SELECT asset_revision+cargo_capacity FROM local_entry_accounts"));
        var account=await new SqliteStateStore(path).ReadLocalEntryAsync(Owner,7,default);
        Check.True(!account.Selected!.Gameplay.Initialized);Check.Equal((byte)3,account.Selected.Level);
        string image=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(image,Image(path));
    }
    private static async Task GameplayAssetsRollback(CaseFiles files)
    {
        string path=await PublishedV4(files);string before=Image(path);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[4];
        steps[4]=published with {Apply=async(db,transaction,token)=>
        {await published.Apply(db,transaction,token);Sql(db,"UPDATE local_entry_characters SET revision=99",transaction);throw new InvalidOperationException("failure after complete gameplay DDL");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(before,Image(path));Check.Equal(4L,ModuleVersion(path,"local-entry"));
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal((long)CurrentLocal,ModuleVersion(path,"local-entry"));
        string external=await PublishedV4(files);Sql(external,"CREATE TABLE external_asset_refs(uid TEXT REFERENCES local_weapon_assets(instance_id));");
        await RejectUnchanged(external,value=>value.InitializeLocalEntryAsync(default));
    }
    private static async Task SpecialAllocatorUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[4].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=5 WHERE module='local-entry'",tx);tx.Commit();}
        string before=Image(path);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var allocator=steps[5];
        steps[5]=allocator with {Apply=async(db,tx,token)=>{await allocator.Apply(db,tx,token);
            Sql(db,"UPDATE local_entry_characters SET revision=99",tx);throw new InvalidOperationException("allocator DDL fault");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(before,Image(path));Check.Equal(5L,ModuleVersion(path,"local-entry"));
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal((long)CurrentLocal,ModuleVersion(path,"local-entry"));
        Check.Equal(1L,Number(path,"SELECT next FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(7L,Number(path,"SELECT revision FROM local_entry_characters"));
    }
    private static async Task BagCapacityUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            await steps[4].Apply(db,tx,default);await steps[5].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=6 WHERE module='local-entry'",tx);tx.Commit();
        }
        var template=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,999,0,1,1,new string('A',64));
        var delivery=LocalMailboxRules.Deliver(200,LocalMailboxState.Empty,"v6-preserved-system",new("SYSTEM","Old reward","Old body",88,[new(template,4,new(0,0))]),17);
        var profile=(LocalGameplayProfile.Empty with {Mailbox=delivery.Next}).MaterializePendingAssets(()=>Guid.Parse("10112233-4455-6677-8899-aabbccddeeff"));
        using(var db=Open(path))using(var update=db.CreateCommand())
        {
            update.CommandText="UPDATE local_entry_characters SET gold=123456,coin=78,gameplay_json=$profile,receipts_json=$receipts;UPDATE local_entry_accounts SET asset_revision=3,cargo_capacity=9;";
            update.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));
            update.Parameters.AddWithValue("$receipts","{\"old-reward\":{\"Key\":\"old-reward\",\"Input\":\"original\",\"Result\":\"frozen\",\"Revision\":7,\"Grants\":[]}}");update.ExecuteNonQuery();
        }
        string facts=Values(path,"SELECT gold,coin,gameplay_json,receipts_json FROM local_entry_characters"),lease=LeaseValues(path),characters=CharacterValues(path),oldWeapon=WeaponAssetValues(path);
        string original=Image(path);var published=steps[6];
        steps[6]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);Sql(db,"UPDATE local_entry_characters SET revision=99,gold=0",tx);throw new InvalidOperationException("capacity DDL fault");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(original,Image(path));Check.Equal(6L,ModuleVersion(path,"local-entry"));
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM pragma_table_info('local_entry_characters') WHERE name='bag_expansion'"));
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        Check.Equal((long)CurrentLocal,ModuleVersion(path,"local-entry"));Check.Equal(24L,Number(path,"SELECT bag_expansion FROM local_entry_characters"));
        Check.Equal(facts,Values(path,"SELECT gold,coin,gameplay_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters"));
        Check.Equal(lease,LeaseValues(path));Check.Equal(characters,CharacterValues(path));Check.Equal(oldWeapon,WeaponAssetValues(path));
        var restored=await store.ReadLocalEntryAsync(Owner,7,default);var assets=await store.ReadAssetsAsync(restored,default);
        Check.Equal(delivery.MailId,restored.Selected!.Gameplay.Mailbox.DeliveryReceipts["v6-preserved-system"].MailId);
        Check.Equal(profile.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId,restored.Selected.Gameplay.ReservedAssets().Single().InstanceId);
        Check.True(!restored.Selected.Gameplay.Initialized);Check.Equal(123456L,assets.Gold);Check.Equal(78L,assets.Coin);Check.Equal((ushort)24,assets.BagExpansion);
        string upgraded=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
        foreach(int invalid in new[]{-1,1,7,25})Check.Throws<SqliteException>(()=>Sql(path,"UPDATE local_entry_characters SET bag_expansion="+invalid));
    }

    private static async Task CashPurchaseLimitsUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            for(int index=4;index<8;index++)await steps[index].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=8 WHERE module='local-entry';"
                +"UPDATE local_entry_characters SET gold=123456,coin=78,bag_expansion=16;"
                +"UPDATE local_entry_accounts SET asset_revision=3,cargo_capacity=9;"
                +"UPDATE local_asset_sequences SET next=73 WHERE name='pet_serial'",tx);tx.Commit();
        }
        Check.Equal(8L,ModuleVersion(path,"local-entry"));
        string[] tables=["local_entry_accounts","local_entry_characters","local_weapon_assets","local_item_assets","local_asset_sequences","local_shared_material_assets"];
        // Compare every historical column; later additive migrations may append new facts.
        var columns=new Dictionary<string,string>();
        using(var db=Open(path))foreach(string table in tables)
        {
            using var command=db.CreateCommand();command.CommandText="PRAGMA table_info("+table+")";
            using var rows=command.ExecuteReader();var names=new List<string>();
            while(rows.Read())names.Add("\""+rows.GetString(1).Replace("\"","\"\"")+"\"");
            columns[table]=string.Join(',',names);
        }
        var facts=tables.ToDictionary(table=>table,table=>Values(path,"SELECT "+columns[table]+" FROM "+table));
        Check.Equal("[\"{}\"]",Values(path,"SELECT gameplay_json FROM local_entry_characters"));
        string original=Image(path);var published=steps[8];
        steps[8]=published with {Apply=async(db,tx,token)=>
        {
            await published.Apply(db,tx,token);
            Sql(db,"INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',106034,0,1);"
                +"UPDATE local_entry_accounts SET cera=0,asset_revision=99;"
                +"UPDATE local_entry_characters SET revision=99,gold=0",tx);
            throw new InvalidOperationException("cash purchase DDL fault");
        }};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(original,Image(path));Check.Equal(8L,ModuleVersion(path,"local-entry"));
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM sqlite_schema WHERE name='local_cash_purchases'"));

        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        Check.Equal((long)CurrentLocal,ModuleVersion(path,"local-entry"));
        Check.Equal(JsonSerializer.Serialize(new[]{"{\"Items\":[],\"TownDisplay\":false,\"AvatarExpansion\":96}"}),Values(path,"SELECT json_extract(gameplay_json,'$.SpecialAssets') FROM local_entry_characters"));
        foreach(string table in tables)
        {
            string projection=table=="local_entry_characters"?columns[table].Replace("\"gameplay_json\"","json_remove(gameplay_json,'$.SpecialAssets')",StringComparison.Ordinal):columns[table];
            Check.Equal(facts[table],Values(path,"SELECT "+projection+" FROM "+table));
        }
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_cash_purchases"));
        string beforeRead=Image(path);
        var account=await store.ReadLocalEntryAsync(Owner,7,default);var assets=await store.ReadAssetsAsync(account,default);
        Check.Equal(beforeRead,Image(path));
        Check.True(!account.Selected!.Gameplay.Initialized && account.Selected.Gameplay.Progression is null);
        Check.Throws<InvalidDataException>(()=>LocalSkillBuilds.Validate(account.Selected.Gameplay with {Initialized=true}));
        Check.Equal(0,assets.CashPurchases.Count);Check.Equal(123456L,assets.Gold);Check.Equal(78L,assets.Coin);
        Check.Equal(500L,assets.Cera);Check.Equal((ushort)16,assets.BagExpansion);

        Sql(path,"INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES('local',106034,0,1),('local',106034,100,2),('local',4294967295,0,4294967295)");
        foreach(string invalid in new[]{"('local',106034,0,2)","('missing',1,0,1)","('local',0,0,1)","('local',1,-1,1)","('local',1,0,0)","('local',4294967296,0,1)","('local',1,0,4294967296)"})
            Check.Throws<SqliteException>(()=>Sql(path,"INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES"+invalid));
        string upgraded=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
        var reopened=new SqliteStateStore(path);account=await reopened.ReadLocalEntryAsync(Owner,7,default);assets=await reopened.ReadAssetsAsync(account,default);
        Check.Equal(3L,Number(path,"SELECT COUNT(*) FROM local_cash_purchases"));
        Check.Equal(2,assets.CashPurchases.Count);Check.Equal(new LocalCashPurchaseCount(100,2),assets.CashPurchases[106034]);
        Check.Equal(uint.MaxValue,assets.CashPurchases[uint.MaxValue].Count);
    }
    private static async Task GameOptionsUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            for(int index=4;index<9;index++)await steps[index].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=9 WHERE module='local-entry'; INSERT INTO local_cash_purchases VALUES('local',106034,0,1)",tx);tx.Commit();
        }
        string original=Image(path),characters=CharacterValues(path),lease=LeaseValues(path);var published=steps[9];
        steps[9]=published with {Apply=async(db,tx,token)=>
        {await published.Apply(db,tx,token);Sql(db,"UPDATE local_entry_accounts SET cera=0",tx);throw new InvalidOperationException("options DDL fault");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(original,Image(path));
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        Check.Equal(characters,CharacterValues(path));Check.Equal(lease,LeaseValues(path));
        Check.Equal(1L,Number(path,"SELECT count FROM local_cash_purchases"));
        Check.Equal(0,(await store.ReadLocalEntryAsync(Owner,7,default)).GameOptions.Length);
        foreach(string value in new[]{"zeroblob(371)","zeroblob(373)","NULL"})
            Check.Throws<SqliteException>(()=>Sql(path,"UPDATE local_entry_accounts SET game_options="+value));
        Sql(path,"UPDATE local_entry_accounts SET game_options=zeroblob(372)");
        string upgraded=Image(path);await store.InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
        Check.Equal(372,(await new SqliteStateStore(path).ReadLocalEntryAsync(Owner,7,default)).GameOptions.Length);
    }
    private static async Task HotkeysUpgrade(CaseFiles files)
    {
        string path=await PublishedV4(files);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            for(int index=4;index<34;index++)await steps[index].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=34 WHERE module='local-entry'; UPDATE local_entry_accounts SET game_options=zeroblob(372)",tx);tx.Commit();
        }
        string taskProgress=Values(path,"SELECT gameplay_json,receipts_json FROM local_entry_characters");
        string permanentReceipts=Values(path,"SELECT * FROM local_character_receipts");
        string original=Image(path),characters=CharacterValues(path),lease=LeaseValues(path);var published=steps[34];
        steps[34]=published with {Apply=async(db,tx,token)=>
        {await published.Apply(db,tx,token);throw new InvalidOperationException("hotkeys DDL fault");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(original,Image(path));
        using(var cancelled=new CancellationTokenSource())
        {
            steps[34]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);cancelled.Cancel();}};
            using(var db=Open(path))await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cancelled.Token));
        }
        Check.Equal(original,Image(path));
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        Check.Equal(characters,CharacterValues(path));Check.Equal(lease,LeaseValues(path));
        Check.Equal(372L,Number(path,"SELECT length(game_options) FROM local_entry_accounts"));
        var account=await store.ReadLocalEntryAsync(Owner,7,default);Check.Equal(0,account.Hotkeys.Length);
        foreach(string value in new[]{"zeroblob(1400)","'text'","NULL"})
            Check.Throws<SqliteException>(()=>Sql(path,"UPDATE local_entry_accounts SET hotkeys="+value));
        using(var save=await store.PrepareSaveAsync(account,account with {Hotkeys=[88,9,10]},false,default))save.Commit();
        Check.Equal(taskProgress,Values(path,"SELECT gameplay_json,receipts_json FROM local_entry_characters"));
        Check.Equal(permanentReceipts,Values(path,"SELECT * FROM local_character_receipts"));
        string upgraded=Image(path);
        // Host initializes foundation first: it must accept an already published v35 database.
        await store.InitializeAsync(default);await store.InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
        Check.Bytes([88,9,10],(await new SqliteStateStore(path).ReadLocalEntryAsync(Owner,7,default)).Hotkeys.ToArray());
    }

}
