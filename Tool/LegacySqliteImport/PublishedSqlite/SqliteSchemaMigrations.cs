using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;

[assembly: InternalsVisibleTo("Serve100.Tests")]

namespace Serve100.Infrastructure.Storage;

internal enum NextSchemaModule { Foundation, Counter, Adjustment, LocalEntry }

internal sealed record SqliteSchemaMigration(int Version, string Name,
    Func<SqliteConnection, SqliteTransaction, CancellationToken, Task> Apply);

/// <summary>Owns Next schema adoption and upgrades; business revisions and leases are independent.</summary>
internal static partial class SqliteSchemaMigrations
{
    internal const string Baseline = "serve100-next";
    internal const int MetadataVersion = 1;
    private const string MetadataTable = "next_schema_metadata", ModulesTable = "next_schema_modules";
    private const string MetadataSql = """
        CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY, version INTEGER NOT NULL CHECK(version>=1));
        CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY, version INTEGER NOT NULL CHECK(version>=1));
        """;
    private const string LocalBaseSql = """
        CREATE TABLE local_entry_accounts (
            account TEXT PRIMARY KEY CHECK(account='local'), owner TEXT NULL,
            epoch INTEGER NOT NULL DEFAULT 0 CHECK(epoch>=0), phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 5),
            selected_id INTEGER NULL, cera INTEGER NOT NULL DEFAULT 0 CHECK(cera>=0));
        CREATE TABLE local_entry_characters (
            id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 65535),
            account TEXT NOT NULL REFERENCES local_entry_accounts(account),
            storage_slot INTEGER NOT NULL CHECK(storage_slot BETWEEN 0 AND 31),
            name TEXT NOT NULL CHECK(length(name) BETWEEN 2 AND 30), name_key TEXT NOT NULL,
            job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 15), level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
            created INTEGER NOT NULL CHECK(created BETWEEN 0 AND 4294967295), revision INTEGER NOT NULL CHECK(revision>=0),
            stats_json TEXT NOT NULL, resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'),
            town INTEGER NOT NULL CHECK(town BETWEEN 0 AND 65535), area INTEGER NOT NULL CHECK(area BETWEEN 0 AND 65535),
            x INTEGER NOT NULL CHECK(x BETWEEN 0 AND 65535), y INTEGER NOT NULL CHECK(y BETWEEN 0 AND 65535),
            direction INTEGER NOT NULL CHECK(direction BETWEEN 0 AND 7), state INTEGER NOT NULL CHECK(state BETWEEN 0 AND 255),
            wire_tail INTEGER NOT NULL CHECK(wire_tail BETWEEN 0 AND 65535),
            UNIQUE(account,storage_slot), UNIQUE(account,name_key));
        INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,cera) VALUES('local',NULL,0,5,NULL,0);
        """;
    private const string WeaponSql = """
        CREATE TABLE local_equipped_weapons (
            character_id INTEGER PRIMARY KEY REFERENCES local_entry_characters(id),
            instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                AND instance_id<>'00000000000000000000000000000000'),
            template_id INTEGER NOT NULL CHECK(template_id BETWEEN 1 AND 4294967294),
            quality_seed INTEGER NOT NULL CHECK(quality_seed BETWEEN 1 AND 999999998),
            durability INTEGER NOT NULL CHECK(durability>=0 AND durability<=maximum_durability),
            maximum_durability INTEGER NOT NULL CHECK(maximum_durability BETWEEN 1 AND 65535),
            minimum_level INTEGER NOT NULL CHECK(minimum_level BETWEEN 1 AND 255),
            usable_jobs INTEGER NOT NULL CHECK(usable_jobs BETWEEN 1 AND 65535),
            resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'));
        """;
    private static readonly string[] ReturnFields = ["return_town", "return_area", "return_x", "return_y", "return_direction"];
    private const string WeaponAssetsSql = """
        CREATE TABLE local_weapon_assets (
            character_id INTEGER NOT NULL REFERENCES local_entry_characters(id),
            instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                AND instance_id<>'00000000000000000000000000000000'),
            template_id INTEGER NOT NULL CHECK(template_id BETWEEN 1 AND 4294967294),
            quality_seed INTEGER NOT NULL CHECK(quality_seed BETWEEN 1 AND 999999998),
            durability INTEGER NOT NULL CHECK(durability>=0 AND durability<=maximum_durability),
            maximum_durability INTEGER NOT NULL CHECK(maximum_durability BETWEEN 1 AND 65535),
            minimum_level INTEGER NOT NULL CHECK(minimum_level BETWEEN 1 AND 255),
            usable_jobs INTEGER NOT NULL CHECK(usable_jobs BETWEEN 1 AND 65535),
            resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'),
            location INTEGER NOT NULL CHECK(location IN (0,3)),
            slot INTEGER NOT NULL CHECK((location=0 AND slot BETWEEN 9 AND 64) OR (location=3 AND slot=12)),
            raw119 BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119),
            UNIQUE(character_id,location,slot));
        """;
    private static readonly string[] WeaponViewTriggers = ["next_equipped_weapons_insert", "next_equipped_weapons_update", "next_equipped_weapons_delete"];
    private sealed record ModuleDefinition(NextSchemaModule Id, string Key, string[] Tables, SqliteSchemaMigration[] Steps);
    // Published steps are append-only. Replaying these exact steps also defines the accepted historical DDL.
    private static readonly ModuleDefinition[] Modules =
    [
        new(NextSchemaModule.Foundation, "foundation", ["foundation_state"],
            [Sql(1, "创建基础键值存储", "CREATE TABLE foundation_state (key TEXT PRIMARY KEY CHECK(length(key)>0), value TEXT NOT NULL);")]),
        new(NextSchemaModule.Counter, "counter", ["test_counter_state", "test_counter_commits"],
            [Sql(1, "创建计数示例及提交凭据", """
                CREATE TABLE test_counter_state (
                    id INTEGER PRIMARY KEY, value INTEGER NOT NULL, revision INTEGER NOT NULL,
                    last_request INTEGER NOT NULL, last_delta INTEGER NOT NULL, epoch INTEGER NOT NULL, owner TEXT NOT NULL);
                CREATE TABLE test_counter_commits (
                    counter_id INTEGER NOT NULL, revision INTEGER NOT NULL, request_id INTEGER NOT NULL,
                    delta INTEGER NOT NULL, value INTEGER NOT NULL, PRIMARY KEY(counter_id,revision));
                """)]),
        new(NextSchemaModule.Adjustment, "adjustment", ["test_adjustment_state"],
            [Sql(1, "创建共同事务示例", """
                CREATE TABLE test_adjustment_state (
                    counter_id INTEGER PRIMARY KEY REFERENCES test_counter_state(id),total_applied INTEGER NOT NULL,
                    operations INTEGER NOT NULL,last_value INTEGER NOT NULL,last_revision INTEGER NOT NULL);
                """)]),
        new(NextSchemaModule.LocalEntry, "local-entry", ["local_entry_accounts", "local_entry_characters", "local_equipped_weapons", "local_weapon_assets", "local_item_assets", "local_asset_sequences", "local_shared_material_assets", "local_cash_purchases", "local_fate_exchange_purchases", "local_account_premium", "local_name_reservations", "local_account_character_services", "local_account_battle_pass"],
            [Sql(1, "创建本地账号和角色", LocalBaseSql),
             Sql(2, "增加完整房间返回点", string.Join('\n', ReturnFields.Select(field =>
                 $"ALTER TABLE local_entry_characters ADD COLUMN {field} INTEGER NULL CHECK({field} BETWEEN 0 AND {(field == "return_direction" ? 7 : 65535)});"))),
             Sql(3, "创建已保存武器实例", WeaponSql),
             new(4, "统一武器包与穿戴实例", UpgradeWeaponAssetsAsync),
             new(5, "保存通用资产钱包及玩法聚合", UpgradeGameplayAssetsAsync),
             Sql(6, "保存特殊资产原生序号分配器", """
                CREATE TABLE local_asset_sequences(name TEXT PRIMARY KEY CHECK(name='pet_serial'),
                    next INTEGER NOT NULL CHECK(next BETWEEN 1 AND 4294967296));
                INSERT INTO local_asset_sequences(name,next) VALUES('pet_serial',1);
                """),
             Sql(7, "保存主背包开放容量", """
                ALTER TABLE local_entry_characters ADD COLUMN bag_expansion INTEGER NOT NULL DEFAULT 24 CHECK(bag_expansion IN (0,8,16,24));
                """),
             Sql(8, "保存账号共享晶体与灵魂完整资产", SharedMaterialAssetsSql),
             Sql(9, "保存商城账号限购次数", """
                CREATE TABLE local_cash_purchases (
                    account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                    restriction_id INTEGER NOT NULL CHECK(restriction_id BETWEEN 1 AND 4294967295),
                    period_start INTEGER NOT NULL CHECK(period_start>=0),
                    count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295),
                    PRIMARY KEY(account,restriction_id,period_start));
                """),
             Sql(10, "保存账号客户端游戏选项", """
                ALTER TABLE local_entry_accounts ADD COLUMN game_options BLOB NOT NULL DEFAULT X'' CHECK(length(game_options) IN (0,372));
                """),
             new(11, "保存命运收藏与账号共用背包", UpgradeCommonInventoryAsync),
             Sql(12, "保存武器职业技能资格", """
                ALTER TABLE local_weapon_assets ADD COLUMN weapon_qualification_json TEXT NOT NULL DEFAULT 'null' CHECK(json_valid(weapon_qualification_json));
                DROP TRIGGER next_equipped_weapons_update;
                CREATE TRIGGER next_equipped_weapons_update INSTEAD OF UPDATE ON local_equipped_weapons BEGIN
                    UPDATE local_weapon_assets SET character_id=NEW.character_id,instance_id=NEW.instance_id,template_id=NEW.template_id,
                        quality_seed=NEW.quality_seed,durability=NEW.durability,maximum_durability=NEW.maximum_durability,
                        minimum_level=NEW.minimum_level,usable_jobs=NEW.usable_jobs,resource_hash=NEW.resource_hash,
                        weapon_qualification_json=CASE WHEN template_id=NEW.template_id AND resource_hash=NEW.resource_hash
                            THEN weapon_qualification_json ELSE 'null' END,
                        attributes_json=CASE WHEN attributes_json='null' THEN 'null' ELSE json_set(attributes_json,'$.QualitySeed',NEW.quality_seed,'$.Durability',NEW.durability) END
                    WHERE instance_id=OLD.instance_id AND location=3 AND slot=12;
                END;
                """),
             Sql(13, "保存命运兑换永久回执", FateExchangeSql),
             new(14, "保存完整角色金库容量与武器槽位", UpgradePersonalCargoAsync),
             new(15, "保留旧装扮栏容量并记录原生扩展格数", UpgradeAvatarCapacityAsync),
             new(16, "修正宠物栏分区并保留旧宠物装备身份", UpgradePetBagAsync),
             new(17, "接入宠物消耗品容器并迁移已确认旧用品", UpgradePetConsumablesAsync),
             Sql(18, "保存账号霸王契约截止时间", """
                CREATE TABLE local_account_premium (
                    account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                    premium_type INTEGER NOT NULL CHECK(premium_type=22),
                    expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 253402300799),
                    PRIMARY KEY(account,premium_type));
                """),
             new(19, "保存账号达人契约截止时间", UpgradeSkillMasterPremiumAsync),
             Sql(20, "保存更名旧名保留期限", """
                CREATE TABLE local_name_reservations (
                    name_key TEXT PRIMARY KEY,
                    character_id INTEGER NOT NULL,
                    expires_at INTEGER NOT NULL CHECK(expires_at>0));
                """),
             new(21, "保存账号角色服务的八槽期限", UpgradeCharacterServicesAsync),
             Sql(22,"保存账号探险记资格与领奖状态","""
                CREATE TABLE local_account_battle_pass (
                    account TEXT PRIMARY KEY REFERENCES local_entry_accounts(account),
                    state_json TEXT NOT NULL CHECK(json_valid(state_json)));
                """),
             Sql(23,"保存账号圣者遗物箱宝物能量","""
                ALTER TABLE local_entry_accounts ADD COLUMN treasure_gauge INTEGER NOT NULL DEFAULT 0 CHECK(treasure_gauge BETWEEN 0 AND 2147483647);
                """),
             new(24, "保存洞察引导模式账号周绑定", UpgradeOculusBindingsAsync),
             new(25, "支持武器快捷栏及兑换实际快捷格", UpgradeItemQuickSlotsAsync),
             new(26, "支持资源声明的无耐久武器", UpgradeZeroDurabilityAsync),
             Sql(27,"保存账号神器装扮升级能量","ALTER TABLE local_entry_accounts ADD COLUMN unique_avatar_gauge INTEGER NOT NULL DEFAULT 0 CHECK(unique_avatar_gauge BETWEEN 0 AND 1000);"),
             new(28, "保存账号晶之契约截止时间", UpgradeCrystalPremiumAsync),
             new(29, "保存账号角色栏扩展并开放原生角色容量", UpgradeCharacterSlotsAsync),
             new(30, "保存流浪武士副武器槽并保留完整武器身份", UpgradeOffhandWeaponAsync),
             Sql(31,"保存账号金库共享金币余额","ALTER TABLE local_entry_accounts ADD COLUMN cargo_gold INTEGER NOT NULL DEFAULT 0 CHECK(typeof(cargo_gold)='integer' AND cargo_gold BETWEEN 0 AND 2147483647);"),
             new(32,"分离永久回执与频繁更新的角色状态",UpgradeCharacterReceiptsAsync),
             new(33,"恢复原生勋章容器并保留旧实例",UpgradeMedalInventoryAsync),

             new(34, "保存账号成长契约截止时间", UpgradeGrowthPremiumAsync),
             Sql(35,"保存账号原生快捷键设置","ALTER TABLE local_entry_accounts ADD COLUMN hotkeys BLOB NOT NULL DEFAULT X'' CHECK(typeof(hotkeys)='blob' AND length(hotkeys)<1400);")])
    ];

    private static SqliteSchemaMigration Sql(int version, string name, string sql) =>
        new(version, name, (db, transaction, token) => ExecuteAsync(db, transaction, sql, token));

    internal static IReadOnlyList<SqliteSchemaMigration> Migrations(NextSchemaModule module) =>
        Array.AsReadOnly(Definition(module).Steps);

    internal static Task InitializeAsync(SqliteConnection db, NextSchemaModule module, CancellationToken token) =>
        InitializeAsync(db, module, Definition(module).Steps, token);

    // The overload lets independent tests inject a failure into a real published chain without global hooks.
    internal static async Task InitializeAsync(SqliteConnection db, NextSchemaModule module,
        IReadOnlyList<SqliteSchemaMigration> steps, CancellationToken token)
    {
        var definition = Definition(module);
        if (steps.Count != definition.Steps.Length || steps.Where((step, index) =>
                step.Version != index + 1 || string.IsNullOrWhiteSpace(step.Name) || step.Apply is null).Any())
            throw new InvalidOperationException("Next database migrations must be named and continuously numbered from v1");
        token.ThrowIfCancellationRequested();
        using var transaction = db.BeginTransaction(deferred: false);
        try
        {
            var tables = Tables(db, transaction);
            bool marked = tables.Contains(MetadataTable) || tables.Contains(ModulesTable);
            Dictionary<string, int> versions;
            if (marked)
            {
                if (!tables.Contains(MetadataTable) || !tables.Contains(ModulesTable))
                    throw Invalid("incomplete schema metadata");
                versions = ReadMetadata(db, transaction);
            }
            else
            {
                if (Scalar(db, transaction, "PRAGMA user_version") != 0)
                    throw Invalid("unrecognized database version marker");
                RequireOnlyTables(db, transaction);
                versions = IdentifyLegacy(db, transaction, tables);
            }
            string? legacyOculus=marked&&module==NextSchemaModule.LocalEntry ? await NormalizeLegacyOculusBranchAsync(db,transaction,versions,token) : null;
            if(marked&&module==NextSchemaModule.LocalEntry)
                await NormalizeLegacyCrystalBranchAsync(db,transaction,versions,steps,token);
            ValidateCatalog(db, transaction, versions, marked);
            if (!marked)
            {
                await ExecuteAsync(db, transaction, MetadataSql, token);
                await ExecuteAsync(db, transaction,
                    $"INSERT INTO {MetadataTable} VALUES('{Baseline}',{MetadataVersion});PRAGMA user_version={MetadataVersion};", token);
                foreach (var (key, version) in versions)
                    await MarkAsync(db, transaction, key, 0, version, token);
            }
            if (module == NextSchemaModule.Adjustment && !versions.ContainsKey("counter"))
                throw Invalid("adjustment requires the initialized counter module");
            int previous = versions.GetValueOrDefault(definition.Key);
            foreach (var step in steps)
            {
                if (step.Version <= previous) continue;
                token.ThrowIfCancellationRequested();
                await step.Apply(db, transaction, token);
                if(module==NextSchemaModule.LocalEntry&&step.Version==24&&legacyOculus is not null)
                    await RestoreLegacyOculusBindingsAsync(db,transaction,legacyOculus,token);
                await MarkAsync(db, transaction, definition.Key, previous, step.Version, token);
                versions[definition.Key] = previous = step.Version;
            }
            // Preserve the old idempotent bootstrap only for an actually enabled LocalEntry module.
            // Existing orphans were rejected before this point; never use a default row to repair them.
            if (module == NextSchemaModule.LocalEntry)
                await ExecuteAsync(db, transaction, """
                    INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,cera)
                        VALUES('local',NULL,0,5,NULL,0) ON CONFLICT(account) DO NOTHING;
                    """, token);
            ValidateCatalog(db, transaction, versions, marked: true);
            var persisted = ReadMetadata(db, transaction);
            if (persisted.Count != versions.Count || versions.Any(pair => persisted.GetValueOrDefault(pair.Key) != pair.Value))
                throw Invalid("module version markers changed");
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
        }
        catch
        {
            // Preserve the original error, including an uncertain COMMIT. Startup must not become ready after it.
            try { transaction.Rollback(); } catch (Exception) { }
            throw;
        }
    }

    private static ModuleDefinition Definition(NextSchemaModule module) => Modules.Single(item => item.Id == module);
    private static InvalidDataException Invalid(string reason) => new("Unsupported Next database: " + reason);

    private static HashSet<string> Tables(SqliteConnection db, SqliteTransaction? transaction)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT name FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*' AND type='table'";
        using var rows = command.ExecuteReader(); var tables = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read())
            tables.Add(rows.GetString(0));
        return tables;
    }

    private static void RequireOnlyTables(SqliteConnection db, SqliteTransaction transaction)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*' AND type IN ('view','trigger')";
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
            throw Invalid("unrecognized views or triggers in an unversioned database");
    }

    private static Dictionary<string, int> ReadMetadata(SqliteConnection db, SqliteTransaction transaction)
    {
        using var reference = Reference(new Dictionary<string, int>());
        foreach (string table in new[] { MetadataTable, ModulesTable }) ValidateTable(db, transaction, reference, table);
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction; command.CommandText = $"SELECT baseline,version FROM {MetadataTable}";
            using var rows = command.ExecuteReader();
            if (!rows.Read() || rows.GetValue(0) is not string baseline || baseline != Baseline
                || rows.GetValue(1) is not long version || version != MetadataVersion || rows.Read())
                throw Invalid("wrong baseline or unsupported metadata version");
        }
        if (Scalar(db, transaction, "PRAGMA user_version") != MetadataVersion) throw Invalid("schema version markers disagree");
        var versions = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction; command.CommandText = $"SELECT module,version FROM {ModulesTable}";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                if (rows.GetValue(0) is not string key || rows.GetValue(1) is not long version)
                    throw Invalid("invalid module version marker");
                var definition = Modules.SingleOrDefault(item => item.Key == key);
                if (definition == null) throw Invalid("unknown module: " + key);
                if (version < 1 || version > definition.Steps.Length)
                    throw Invalid($"module {key} version {version} is not supported by this build (supported: 1..{definition.Steps.Length}); use matching or newer server code; the database was not downgraded");
                if (!versions.TryAdd(key, (int)version)) throw Invalid("duplicate module version: " + key);
            }
        }
        return versions;
    }

    private static Dictionary<string, int> IdentifyLegacy(SqliteConnection db, SqliteTransaction transaction, HashSet<string> tables)
    {
        var versions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var module in Modules)
        {
            if (!module.Tables.Any(tables.Contains)) continue;
            int version = 1;
            if (module.Id == NextSchemaModule.LocalEntry)
            {
                if (tables.Contains("local_weapon_assets")) throw Invalid("unversioned unified weapon assets");
                if (!tables.Contains("local_entry_accounts") || !tables.Contains("local_entry_characters"))
                    throw Invalid("incomplete local-entry tables");
                var columns = Rows(db, transaction, "PRAGMA table_xinfo('local_entry_characters')");
                int count = ReturnFields.Count(field => columns.Any(row => row.Split('|')[1] == field));
                if (count is not (0 or 5)) throw Invalid("incomplete local-entry return columns");
                version = count == 5 ? 2 : 1;
                if (tables.Contains("local_equipped_weapons"))
                {
                    if (version != 2) throw Invalid("weapon table without the historical return columns");
                    version = 3;
                }
            }
            versions.Add(module.Key, version);
        }
        return versions;
    }

    private static SqliteConnection Reference(IReadOnlyDictionary<string, int> versions)
    {
        var reference = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        try
        {
            reference.Open(); Execute(reference, null, MetadataSql);
            foreach (var module in Modules)
            {
                if (!versions.TryGetValue(module.Key, out int version)) continue;
                using var transaction = reference.BeginTransaction();
                foreach (var step in module.Steps.Where(step => step.Version <= version))
                    step.Apply(reference, transaction, CancellationToken.None).GetAwaiter().GetResult();
                transaction.Commit();
            }
            return reference;
        }
        catch { reference.Dispose(); throw; }
    }

    private static void ValidateCatalog(SqliteConnection db, SqliteTransaction transaction,
        IReadOnlyDictionary<string, int> versions, bool marked)
    {
        if (versions.ContainsKey("adjustment") && !versions.ContainsKey("counter")) throw Invalid("adjustment without counter tables");
        bool legacy=IsLegacyOculusBranch(db,transaction,versions);
        bool legacyCrystal=IsLegacyCrystalBranch(db,transaction,versions);
        IReadOnlyDictionary<string,int> expectedVersions=legacy
            ?new Dictionary<string,int>(versions){["local-entry"]=LegacyOculusBaseVersion(db,transaction,versions)!.Value}
            :legacyCrystal?new Dictionary<string,int>(versions){["local-entry"]=versions["local-entry"]-1}:versions;
        using var reference = Reference(expectedVersions);
        if(legacy)
        {
            using var referenceTx=reference.BeginTransaction();
            UpgradeOculusBindingsAsync(reference,referenceTx,CancellationToken.None).GetAwaiter().GetResult();referenceTx.Commit();
        }
        if(legacyCrystal)
        {
            using var referenceTx=reference.BeginTransaction();
            UpgradeCrystalPremiumAsync(reference,referenceTx,CancellationToken.None).GetAwaiter().GetResult();referenceTx.Commit();
        }
        ValidateCatalogAgainst(db,transaction,reference,marked);
    }

    private static void ValidateCatalogAgainst(SqliteConnection db,SqliteTransaction transaction,SqliteConnection reference,bool marked)
    {
        var expected = Tables(reference, null);
        if (!marked) { expected.Remove(MetadataTable); expected.Remove(ModulesTable); }
        var actual = Tables(db, transaction);
        var protectedTables = Modules.SelectMany(module => module.Tables).ToHashSet(StringComparer.Ordinal);
        if (marked ? !expected.IsSubsetOf(actual) || actual.Any(table => protectedTables.Contains(table) && !expected.Contains(table))
            : !actual.SetEquals(expected)) throw Invalid("unknown, missing or unregistered tables");
        foreach (string table in expected) ValidateTable(db, transaction, reference, table);
        ValidateProtectedObjects(db, transaction, reference);
        if (Rows(db, transaction, "PRAGMA foreign_key_check").Length != 0) throw Invalid("foreign key data mismatch");
    }

    private static void ValidateProtectedObjects(SqliteConnection db, SqliteTransaction transaction, SqliteConnection reference)
    {
        var expected = Objects(reference, null); var actual = Objects(db, transaction);
        foreach (var (name, definition) in expected)
        {
            if (!actual.TryGetValue(name, out var current) || current.Type != definition.Type
                || NormalizeDefinition(current.Sql) != NormalizeDefinition(definition.Sql))
                throw Invalid("view or trigger definition mismatch: " + name);
        }
        var protectedNames = Modules.SelectMany(module => module.Tables).Concat(WeaponViewTriggers).ToHashSet(StringComparer.Ordinal);
        if (actual.Keys.Any(name => protectedNames.Contains(name) && !expected.ContainsKey(name)))
            throw Invalid("unexpected protected view or trigger");
    }

    private static Dictionary<string, (string Type, string Sql)> Objects(SqliteConnection db, SqliteTransaction? transaction)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT name,type,sql FROM sqlite_schema WHERE type IN ('view','trigger')";
        using var rows = command.ExecuteReader(); var objects = new Dictionary<string, (string Type, string Sql)>(StringComparer.Ordinal);
        while (rows.Read()) objects.Add(rows.GetString(0), (rows.GetString(1), rows.GetString(2)));
        return objects;
    }

    private static async Task UpgradeWeaponAssetsAsync(SqliteConnection db, SqliteTransaction transaction, CancellationToken token)
    {
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE tbl_name='local_equipped_weapons' AND type IN ('index','trigger') AND name NOT GLOB 'sqlite_*'";
            if (Convert.ToInt64(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) != 0)
                throw Invalid("custom indexes or triggers on the retired weapon table require an explicit migration");
        }
        await ExecuteAsync(db, transaction, WeaponAssetsSql, token);
        var weapons = new List<object[]>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction; command.CommandText = "SELECT * FROM local_equipped_weapons ORDER BY character_id";
            using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
                weapons.Add(Enumerable.Range(0, rows.FieldCount).Select(rows.GetValue).ToArray());
        }
        foreach (var weapon in weapons)
        {
            token.ThrowIfCancellationRequested();
            // The old table had no raw record. Populate only the four independently confirmed fields;
            // identity, resource facts and character revision are copied unchanged.
            var raw = new byte[119]; BinaryPrimitives.WriteUInt16LittleEndian(raw, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), checked((uint)(long)weapon[2]));
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), checked((uint)(long)weapon[3]));
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), checked((ushort)(long)weapon[4]));
            using var command = db.CreateCommand(); command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119)
                VALUES($character,$instance,$template,$quality,$durability,$maximum,$level,$jobs,$hash,3,12,$raw);
                """;
            string[] parameters = ["$character", "$instance", "$template", "$quality", "$durability", "$maximum", "$level", "$jobs", "$hash"];
            for (int index = 0; index < parameters.Length; index++) command.Parameters.AddWithValue(parameters[index], weapon[index]);
            command.Parameters.AddWithValue("$raw", raw); await command.ExecuteNonQueryAsync(token);
        }
        await ExecuteAsync(db, transaction, "DROP TABLE local_equipped_weapons;" + WeaponCompatibilitySql(), token);
    }

    private static string WeaponCompatibilitySql() => $$"""
        CREATE VIEW local_equipped_weapons AS
            SELECT character_id,instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash
            FROM local_weapon_assets WHERE location=3 AND slot=12;
        CREATE TRIGGER next_equipped_weapons_insert INSTEAD OF INSERT ON local_equipped_weapons BEGIN
            INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119)
            VALUES(NEW.character_id,NEW.instance_id,NEW.template_id,NEW.quality_seed,NEW.durability,NEW.maximum_durability,
                NEW.minimum_level,NEW.usable_jobs,NEW.resource_hash,3,12,{{LegacyRawSql()}});
        END;
        CREATE TRIGGER next_equipped_weapons_update INSTEAD OF UPDATE ON local_equipped_weapons BEGIN
            UPDATE local_weapon_assets SET character_id=NEW.character_id,instance_id=NEW.instance_id,template_id=NEW.template_id,
                quality_seed=NEW.quality_seed,durability=NEW.durability,maximum_durability=NEW.maximum_durability,
                minimum_level=NEW.minimum_level,usable_jobs=NEW.usable_jobs,resource_hash=NEW.resource_hash
            WHERE instance_id=OLD.instance_id AND location=3 AND slot=12;
        END;
        CREATE TRIGGER next_equipped_weapons_delete INSTEAD OF DELETE ON local_equipped_weapons BEGIN
            DELETE FROM local_weapon_assets WHERE instance_id=OLD.instance_id AND location=3 AND slot=12;
        END;
        """;

    private static string LegacyRawSql()
    {
        // A byte lookup avoids Unicode char() encoding and any dependency on optional SQLite functions.
        string lookup = string.Concat(Enumerable.Range(0, 256).Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
        string Byte(string field, int shift) => $"substr(X'{lookup}',((NEW.{field} >> {shift}) & 255)+1,1)";
        return "CAST(X'0C00'||" + string.Join("||", Enumerable.Range(0, 4).Select(index => Byte("template_id", index * 8)))
            + "||" + string.Join("||", Enumerable.Range(0, 4).Select(index => Byte("quality_seed", index * 8)))
            + "||X'00'||" + Byte("durability", 0) + "||" + Byte("durability", 8) + "||zeroblob(106) AS BLOB)";
    }

    private static void ValidateTable(SqliteConnection db, SqliteTransaction? transaction, SqliteConnection reference, string table)
    {
        foreach (string pragma in new[] { "table_xinfo", "foreign_key_list" })
            if (!Rows(db, transaction, $"PRAGMA {pragma}('{table}')").SequenceEqual(Rows(reference, null, $"PRAGMA {pragma}('{table}')")))
                throw Invalid("table structure mismatch: " + table);
        if (!UniqueKeys(db, transaction, table).SequenceEqual(UniqueKeys(reference, null, table)))
            throw Invalid("unique keys mismatch: " + table);
        // PRAGMA omits CHECK/AUTOINCREMENT. Compare tokens from the exact published chain, not arbitrary SQL equivalence.
        if (NormalizeDefinition(TableSql(db, transaction, table)) != NormalizeDefinition(TableSql(reference, null, table)))
            throw Invalid("table definition mismatch: " + table);
    }

    private static string TableSql(SqliteConnection db, SqliteTransaction? transaction, string table)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT sql FROM sqlite_schema WHERE type='table' AND name=$table";
        command.Parameters.AddWithValue("$table", table);
        return command.ExecuteScalar() as string ?? throw Invalid("missing table definition: " + table);
    }

    private static string NormalizeDefinition(string sql)
    {
        var result = new StringBuilder(sql.Length);
        for (int index = 0; index < sql.Length; index++)
        {
            char value = sql[index];
            if (char.IsWhiteSpace(value)) continue;
            if (value == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            { while (index + 1 < sql.Length && sql[index + 1] is not ('\r' or '\n')) index++; continue; }
            if (value == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                int end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (end < 0) throw Invalid("unterminated SQL comment");
                index = end + 1; continue;
            }
            if (value is '\'' or '"' or '`' or '[')
            {
                char end = value == '[' ? ']' : value; result.Append(value);
                bool closed = false;
                while (++index < sql.Length)
                {
                    result.Append(sql[index]);
                    if (sql[index] != end) continue;
                    if (end != ']' && index + 1 < sql.Length && sql[index + 1] == end)
                    { result.Append(sql[++index]); continue; }
                    closed = true; break;
                }
                if (!closed) throw Invalid("unterminated quoted SQL token");
            }
            else if (char.IsLetterOrDigit(value) || value == '_')
            {
                result.Append(char.ToLowerInvariant(value));
                while (index + 1 < sql.Length && (char.IsLetterOrDigit(sql[index + 1]) || sql[index + 1] == '_'))
                    result.Append(char.ToLowerInvariant(sql[++index]));
            }
            else result.Append(value);
            result.Append('\u001f');
        }
        return result.ToString();
    }

    private static string[] UniqueKeys(SqliteConnection db, SqliteTransaction? transaction, string table)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = $"PRAGMA index_list('{table}')";
        var indexes = new List<(string Name, int Partial)>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) if (rows.GetInt32(2) != 0) indexes.Add((rows.GetString(1), rows.GetInt32(4)));
        return indexes.Select(index => index.Partial + ":" + string.Join('|', Rows(db, transaction,
            "PRAGMA index_xinfo('" + index.Name.Replace("'", "''", StringComparison.Ordinal) + "')")))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static string[] Rows(SqliteConnection db, SqliteTransaction? transaction, string sql)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        using var rows = command.ExecuteReader(); var result = new List<string>();
        while (rows.Read()) result.Add(string.Join('|', Enumerable.Range(0, rows.FieldCount)
            .Select(index => rows.IsDBNull(index) ? "<null>" : Convert.ToString(rows.GetValue(index), CultureInfo.InvariantCulture))));
        return result.ToArray();
    }

    private static long Scalar(SqliteConnection db, SqliteTransaction transaction, string sql)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static async Task MarkAsync(SqliteConnection db, SqliteTransaction transaction, string module, int previous, int next, CancellationToken token)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = previous == 0 ? $"INSERT INTO {ModulesTable}(module,version) VALUES($module,$next)"
            : $"UPDATE {ModulesTable} SET version=$next WHERE module=$module AND version=$previous";
        command.Parameters.AddWithValue("$module", module); command.Parameters.AddWithValue("$next", next);
        if (previous != 0) command.Parameters.AddWithValue("$previous", previous);
        if (await command.ExecuteNonQueryAsync(token) != 1) throw Invalid("module migration marker changed");
    }

    private static void Execute(SqliteConnection db, SqliteTransaction? transaction, string sql)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql; command.ExecuteNonQuery();
    }
    private static async Task ExecuteAsync(SqliteConnection db, SqliteTransaction transaction, string sql, CancellationToken token)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
