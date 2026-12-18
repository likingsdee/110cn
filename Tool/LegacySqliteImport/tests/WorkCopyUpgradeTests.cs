using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

internal static class WorkCopyUpgradeTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("Upgrade runs the published v31 receipt split on a sealed work copy", UpgradesMarkedAsync);
        yield return ("Upgrade adopts unmarked v3 weapons using the published chain", UpgradesUnmarkedAsync);
        yield return ("Upgrade recognizes the exact published Oculus and Crystal histories", UpgradesPublishedBranchesAsync);
        yield return ("Upgrade rejects unknown, drifted, unsealed or occupied paths", RejectsUnsafeInputsAsync);
        yield return ("A failed Plan publishes no partially upgraded work copy", FailedPlanDoesNotPublishAsync);
    }

    private static async Task UpgradesMarkedAsync()
    {
        using var files = await UpgradeFiles.CreateAsync(31, marked: true);
        files.Execute(files.Source, """
            UPDATE local_entry_characters SET receipts_json='{ "future":{"Title":"雪","Title":"峰","Amount":18446744073709551615}}'
            WHERE id=7;
            UPDATE sqlite_sequence SET seq=321 WHERE name='local_entry_characters';
            """);
        string sha256 = Hash(files.Source);
        var report = await SourceWorkCopyUpgrade.UpgradeAsync(files.Source, sha256, files.Destination, default);
        Check(report.SourceSha256 == sha256 && Hash(files.Source) == sha256, "Original seal changed");
        Check(report.SourceModules.Contains(new SourceModulePlan("local-entry", 31)), "Original marker was lost");
        Check(report.Plan.Modules.Contains(new SourceModulePlan("local-entry", 35)), "Published chain did not finish");
        Check(report.Plan.SourceSha256 == Hash(files.Destination), "Published work copy hash differs");
        SourceSnapshotSealTests.CheckPrivateFile(files.Destination);
        string repeatedPath = Path.Combine(Path.GetDirectoryName(files.Destination)!, "repeated work copy 雪.db");
        var repeated = await SourceWorkCopyUpgrade.UpgradeAsync(files.Source, sha256, repeatedPath, default);
        Check(repeated.Plan.SourceSha256 == report.Plan.SourceSha256 && Hash(repeatedPath) == report.Plan.SourceSha256,
            "Repeated v31 upgrade changed normalized bytes");
        SourceSnapshotSealTests.CheckPrivateFile(repeatedPath);
        File.Delete(repeatedPath);
        Check(report.Plan.LocalEntry is { CharacterIdHighWater: 321, MaxCharacterId: 7 }, "ID history changed");
        Check((long?)files.Read(files.Source, "SELECT version FROM next_schema_modules WHERE module='local-entry'") == 31,
            "Original marker changed");
        Check((long?)files.Read(files.Destination, "SELECT cera FROM local_entry_accounts WHERE account='local'") == 987,
            "Original account CERA changed");
        Check((string?)files.Read(files.Destination, "SELECT receipts_json FROM local_character_receipts WHERE character_id=7")
            == """{ "future":{"Title":"雪","Title":"峰","Amount":18446744073709551615}}""", "Receipt content changed");
        Check((string?)files.Read(files.Destination, "SELECT name FROM local_entry_characters WHERE id=7") == "雪山",
            "Character name changed");
        files.CheckOnlySourceAndDestination();
    }

    private static async Task UpgradesUnmarkedAsync()
    {
        using var files = await UpgradeFiles.CreateAsync(3, marked: false);
        files.Execute(files.Source, """
            INSERT INTO local_equipped_weapons VALUES
            (7,'0123456789abcdef1032547698badcfe',123,456,7,8,1,1,HEX(ZEROBLOB(32)));
            """);
        string sha256 = Hash(files.Source);
        var report = await SourceWorkCopyUpgrade.UpgradeAsync(files.Source, sha256, files.Destination, default);
        Check(report.SourceModules.SequenceEqual([new SourceModulePlan("local-entry", 3)]), "Original modules changed");
        Check(report.Plan.Modules.SequenceEqual([new SourceModulePlan("foundation", 1), new SourceModulePlan("local-entry", 35)]),
            "Unexpected module was installed");
        Check(report.Plan.LocalEntry is { AssetUidCount: 1 }, "Legacy weapon identity was lost");
        Check((long?)files.Read(files.Destination, "SELECT durability FROM local_weapon_assets WHERE character_id=7") == 7,
            "Legacy weapon durability was lost");
        Check(Hash(files.Source) == sha256, "Unmarked source changed");
        files.CheckOnlySourceAndDestination();
    }

    private static async Task UpgradesPublishedBranchesAsync()
    {
        using var oculus = await UpgradeFiles.CreateAsync(13, marked: true);
        await oculus.ApplyBranchStepAsync(24, marker: 14);
        oculus.Execute(oculus.Source, "UPDATE local_entry_accounts SET oculus_guide_bindings_json='[ ]'");
        string oculusHash = Hash(oculus.Source);
        var oculusPlan = await SourceWorkCopyUpgrade.UpgradeAsync(oculus.Source, oculusHash, oculus.Destination, default);
        Check(oculusPlan.SourceModules.Contains(new SourceModulePlan("local-entry", 14)), "Oculus marker was lost");
        Check((string?)oculus.Read(oculus.Destination, "SELECT oculus_guide_bindings_json FROM local_entry_accounts") == "[ ]",
            "Oculus history bytes changed");
        Check(Hash(oculus.Source) == oculusHash, "Oculus source changed");
        oculus.CheckOnlySourceAndDestination();

        using var crystal = await UpgradeFiles.CreateAsync(25, marked: true);
        await crystal.ApplyBranchStepAsync(28, marker: 26);
        crystal.Execute(crystal.Source, "INSERT INTO local_account_premium VALUES('local',97,1800000097)");
        string crystalHash = Hash(crystal.Source);
        var crystalPlan = await SourceWorkCopyUpgrade.UpgradeAsync(crystal.Source, crystalHash, crystal.Destination, default);
        Check(crystalPlan.SourceModules.Contains(new SourceModulePlan("local-entry", 26)), "Crystal marker was lost");
        Check((long?)crystal.Read(crystal.Destination, "SELECT expires_at FROM local_account_premium WHERE premium_type=97")
            == 1800000097L, "Crystal deadline was lost");
        Check(Hash(crystal.Source) == crystalHash, "Crystal source changed");
        crystal.CheckOnlySourceAndDestination();
    }

    private static async Task RejectsUnsafeInputsAsync()
    {
        using var files = await UpgradeFiles.CreateAsync(31, marked: true);
        await RejectAsync<InvalidDataException>(files, new string('0', 64), "SHA-256");
        File.WriteAllText(files.Source + "-journal", "");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "sidecar");
        File.Delete(files.Source + "-journal");
        File.WriteAllText(files.Destination + "-wal", "");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "sidecar");
        File.Delete(files.Destination + "-wal");
        File.WriteAllText(files.Destination, "existing");
        await RejectAsync<IOException>(files, Hash(files.Source), "already exists");
        Check(File.ReadAllText(files.Destination) == "existing", "Existing output was touched");
        File.Delete(files.Destination);
        files.Execute(files.Source, "UPDATE next_schema_modules SET version=999 WHERE module='local-entry'");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "999");
        files.Execute(files.Source, "UPDATE next_schema_modules SET version=31 WHERE module='local-entry'; CREATE INDEX extra_business ON local_entry_characters(level)");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "extra_business");
        files.Execute(files.Source, "DROP INDEX extra_business; ALTER TABLE local_entry_characters ADD COLUMN unknown_fact TEXT");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "changed catalog table: local_entry_characters");
        files.CheckOnlySourceAndDestination();
        Check(!File.Exists(files.Destination), "Rejected source published an output");
    }

    private static async Task FailedPlanDoesNotPublishAsync()
    {
        using var files = await UpgradeFiles.CreateAsync(31, marked: true);
        files.Execute(files.Source, "INSERT INTO foundation_state VALUES('invalid',X'61')");
        await RejectAsync<InvalidDataException>(files, Hash(files.Source), "foundation_state.value");
        files.CheckOnlySourceAndDestination();
        Check(!File.Exists(files.Destination), "Failed typed Plan published an output");
    }

    private static async Task RejectAsync<T>(UpgradeFiles files, string expectedSha256, string reason) where T : Exception
    {
        string original = Hash(files.Source);
        try { await SourceWorkCopyUpgrade.UpgradeAsync(files.Source, expectedSha256, files.Destination, default); }
        catch (T error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase))
        {
            Check(Hash(files.Source) == original, "Rejected source changed");
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name} containing {reason}");
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal sealed class UpgradeFiles : IDisposable
    {
        private readonly string directory = Path.Combine(ProtectedSqliteWorkspace.Root, "s9a1-upgrade-test-" + Guid.NewGuid().ToString("N"));
        internal string Source => Path.Combine(directory, "sealed 雪山 #.db");
        internal string Destination => Path.Combine(directory, "work copy 雪山 #.db");

        internal static async Task<UpgradeFiles> CreateAsync(int version, bool marked)
        {
            var files = new UpgradeFiles();
            Directory.CreateDirectory(files.directory);
            SqliteWindowsLoader.Register();
            try
            {
                using var db = Open(files.Source, SqliteOpenMode.ReadWriteCreate);
                if (marked)
                    await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Foundation, default);
                using var tx = db.BeginTransaction();
                foreach (var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(version))
                    await step.Apply(db, tx, default);
                using var setup = db.CreateCommand();
                setup.Transaction = tx;
                setup.CommandText = """
                    UPDATE local_entry_accounts SET cera=987 WHERE account='local';
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                        resource_hash,town,area,x,y,direction,state,wire_tail)
                        VALUES(7,'local',0,'雪山','雪山',0,1,1,0,'{"Values":{}}',HEX(ZEROBLOB(32)),38,1,450,234,5,0,100);
                    """;
                if (marked)
                {
                    setup.CommandText += "; INSERT INTO next_schema_modules VALUES('local-entry',$version)";
                    setup.Parameters.AddWithValue("$version", version);
                }
                setup.ExecuteNonQuery();
                tx.Commit();
                return files;
            }
            catch { files.Dispose(); throw; }
        }

        internal async Task ApplyBranchStepAsync(int step, int marker)
        {
            using var db = Open(Source, SqliteOpenMode.ReadWrite);
            using var tx = db.BeginTransaction();
            await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Single(item => item.Version == step)
                .Apply(db, tx, default);
            using var update = db.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE next_schema_modules SET version=$version WHERE module='local-entry'";
            update.Parameters.AddWithValue("$version", marker);
            update.ExecuteNonQuery();
            tx.Commit();
        }

        internal object? Read(string path, string sql) => Execute(path, sql, SqliteOpenMode.ReadOnly);

        internal object? Execute(string path, string sql, SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
        {
            using var db = Open(path, mode);
            using var query = db.CreateCommand();
            query.CommandText = sql;
            return query.ExecuteScalar();
        }

        private static SqliteConnection Open(string path, SqliteOpenMode mode)
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = SqliteWindowsLoader.DatabasePath(path), Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
            db.Open();
            return db;
        }

        internal void CheckOnlySourceAndDestination() =>
            Check(Directory.EnumerateFileSystemEntries(directory).All(path => path == Source || path == Destination),
                "A staging file or sidecar remained");

        public void Dispose() => Directory.Delete(directory, recursive: true);
    }
}
