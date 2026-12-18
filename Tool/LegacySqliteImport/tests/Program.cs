using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

bool mysql=args.Length>0&&args[0]=="--mysql";
int filterIndex=mysql?1:0;
string? filter=args.Length==filterIndex+2&&args[filterIndex]=="--case"?args[filterIndex+1]:null;
if (args.Length!=filterIndex&&(filter is null||string.IsNullOrWhiteSpace(filter)))
{
    Console.Error.WriteLine("Usage: Serve100.LegacySqliteImport.Tests [--mysql] [--case <substring>]");
    return 2;
}
using var scratch = ProtectedSqliteWorkspace.InitializeForProcess();
var tests = new List<(string Name, Func<Task> Run)>
{
    ("Sealed v35 snapshot keeps binary facts, modules and deleted-ID high water", ReadsSealedSnapshot),
    ("Plan refuses unsealed files, wrong identity, schema and storage classes", RejectsSealAndShape),
    ("Plan refuses cross-table UID reuse, staged rows and invalid high water", RejectsInvalidIdentity)
};
tests.AddRange(WorkCopyUpgradeTests.Cases());
tests.AddRange(Serve100.Tests.PersonalCargoMigrationTests.Cases());
tests.AddRange(Serve100.Tests.AvatarCapacityMigrationTests.Cases());
tests.AddRange(Serve100.Tests.PetBagMigrationTests.Cases());
tests.AddRange(Serve100.Tests.CharacterSlotMigrationTests.Cases());
tests.AddRange(Serve100.Tests.DatabaseMigrationTests.Cases());
tests.AddRange(Serve100.Tests.ItemQuickSlotMigrationTests.Cases());
tests.AddRange(Serve100.Tests.ZeroDurabilityMigrationTests.Cases());
tests.AddRange(Serve100.Tests.OffhandWeaponMigrationTests.Cases());
tests.AddRange(Serve100.Tests.CrystalPremiumMigrationTests.Cases());
tests.AddRange(Serve100.Tests.AccountCargoGoldMigrationTests.Cases());
tests.AddRange(Serve100.Tests.FateInventoryMigrationTests.Cases());
tests.AddRange(Serve100.Tests.FateExchangeMigrationTests.Cases());
tests.AddRange(Serve100.Tests.GameplayReceiptMigrationTests.Cases());
tests.AddRange(Serve100.Tests.PetConsumableMigrationTests.Cases());
tests.AddRange(Serve100.Tests.OculusGuideBindingMigrationTests.Cases());
tests.AddRange(Serve100.Tests.TownTransitionMigrationTests.Cases());
tests.AddRange(Serve100.Tests.SharedMaterialMigrationTests.Cases());
tests.AddRange(Serve100.Tests.LocalWeaponMigrationTests.Cases());
tests.AddRange(SourceSnapshotSealTests.Cases());
tests.AddRange(ProtectedSqliteWorkspaceTests.Cases());
tests.AddRange(ReviewedBatchTargetTests.Cases());
tests.AddRange(ReviewedCandidateArtifactTests.Cases());
tests.AddRange(ReviewedLegacyGmProducerTests.Cases());
tests.Add(("Restored verification pins the backup manifest, payload and standalone receipt", RestoredRowsVerificationTests.EvidenceAsync));
if (mysql)
{
    tests.AddRange(RaidEmptyMapTests.Cases());
    tests.AddRange(FoundationImportTests.Cases());
    tests.Add(("MySQL full SQLite map roundtrips every business table and preserves derived registries", SnapshotImportTests.RoundtripAsync));
    tests.Add(("MySQL full SQLite map resumes batches after roles and preserves a receipt over 32 MiB", SnapshotImportTests.RoundtripBatchesAsync));
    tests.Add(("MySQL full SQLite map interrupts and resumes every batch ordinal", SnapshotImportTests.InterruptEveryBatchAsync));
    tests.Add(("MySQL read-only verification reproduces the published upgrade from the reviewed original seal", SnapshotImportTests.VerifyDerivedBatchesAsync));
    tests.Add(("MySQL restored verification preserves the origin binding and detects same-count drift", RestoredRowsVerificationTests.VerifyAsync));
}
if(filter is not null)tests=tests.Where(test=>test.Name.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToList();
if(tests.Count==0)throw new ArgumentException("No legacy import tests match the requested filter.");
int failed = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failed++; Console.Error.WriteLine($"FAIL {name}\n{error}"); }
}
Console.WriteLine($"Tests {tests.Count - failed}/{tests.Count}");
return failed == 0 ? 0 : 1;

static async Task ReadsSealedSnapshot()
{
    using var fixture = await Fixture.CreateAsync(encoding: "UTF-16le", allModules: true);
    fixture.Execute("""
        INSERT INTO foundation_state VALUES('雪山','a雪b');
        INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
            resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(321,'local',1,'Deleted','deleted',0,1,1,0,'{"Values":{}}',REPLACE(HEX(ZEROBLOB(32)),'0','A'),38,1,450,234,5,0,100);
        DELETE FROM local_character_receipts WHERE character_id=321;
        DELETE FROM local_entry_characters WHERE id=321;
        UPDATE local_character_receipts SET receipts_json='{"future":{"Amount":18446744073709551615,"Title":"雪","Title":"峰"}}' WHERE character_id=7;
        INSERT INTO local_shared_material_assets(instance_id,template_json,count,slot,attributes_json,raw119,detail)
            VALUES('0123456789abcdef1032547698badcfe','{"TemplateId":3033}',1,363,'null',ZEROBLOB(119),X'00FFC0');
        """);
    string sha256 = fixture.Hash();
    var first = await SourceSnapshotPlanner.BuildAsync(fixture.Path, sha256, default);
    var repeated = await SourceSnapshotPlanner.BuildAsync(fixture.Path, sha256, default);
    Check(first.SourceSha256 == sha256 && fixture.Hash() == sha256, "Source hash was not preserved");
    Check(first.SourceEncoding == "UTF-16le", "SQLite encoding is missing");
    Check(first.Modules.Select(module => (module.Name, module.Version)).SequenceEqual(
        new[] { ("foundation", 1), ("counter", 1), ("adjustment", 1), ("local-entry", 35) }), "Module projection changed");
    Check(first.Tables.Count == 17, "Business table count changed");
    Check(first.Tables.SequenceEqual(repeated.Tables), "Table facts were not deterministic");
    Check(first.LocalEntry is { CharacterIdHighWater: 321, MaxCharacterId: 7, PetSerialNext: 1, AssetUidCount: 1 },
        "Persisted allocator or UID facts were lost");
    Check(first.Tables.Single(table => table.Name == "local_character_receipts").Rows == 1, "Receipt rows were lost");
    fixture.Execute("UPDATE local_character_receipts SET receipts_json=REPLACE(receipts_json,'峰','山') WHERE character_id=7");
    var changed = await SourceSnapshotPlanner.BuildAsync(fixture.Path, fixture.Hash(), default);
    Check(first.Tables.Single(table => table.Name == "local_character_receipts").Sha256 !=
        changed.Tables.Single(table => table.Name == "local_character_receipts").Sha256, "Receipt byte changes were missed");
    Check(first.Tables.Single(table => table.Name == "foundation_state") == changed.Tables.Single(table => table.Name == "foundation_state"),
        "An unrelated table digest changed");
}

static async Task RejectsSealAndShape()
{
    using var fixture = await Fixture.CreateAsync();
    string sha256 = fixture.Hash();
    await Reject(fixture.Path, new string('0', 64), "SHA-256");
    string sidecar = fixture.Path + "-wal";
    File.WriteAllBytes(sidecar, []);
    try { await Reject(fixture.Path, sha256, "sidecar"); }
    finally { File.Delete(sidecar); }
    Check(fixture.Hash() == sha256, "Rejected source changed");

    fixture.Execute("CREATE INDEX unknown_extension ON local_entry_characters(level)");
    await Reject(fixture.Path, fixture.Hash(), "unknown_extension");
    fixture.Execute("DROP INDEX unknown_extension; UPDATE next_schema_modules SET version=34 WHERE module='local-entry'");
    await Reject(fixture.Path, fixture.Hash(), "local-entry");
    fixture.Execute("UPDATE next_schema_modules SET version=35 WHERE module='local-entry'; INSERT INTO foundation_state VALUES('blob',X'61')");
    await Reject(fixture.Path, fixture.Hash(), "foundation_state.value");
    fixture.Execute("DELETE FROM foundation_state; INSERT INTO foundation_state VALUES(NULL,'a')");
    await Reject(fixture.Path, fixture.Hash(), "foundation_state.key");
    fixture.Execute("DELETE FROM foundation_state; DELETE FROM local_character_receipts WHERE character_id=7");
    await Reject(fixture.Path, fixture.Hash(), "receipt");
}

static async Task RejectsInvalidIdentity()
{
    using var fixture = await Fixture.CreateAsync();
    fixture.Execute("UPDATE sqlite_sequence SET seq=6 WHERE name='local_entry_characters'");
    await Reject(fixture.Path, fixture.Hash(), "high water");
    fixture.Execute("UPDATE sqlite_sequence SET seq=7 WHERE name='local_entry_characters'");
    fixture.Execute("""
        INSERT INTO local_item_assets(instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES('0123456789abcdef1032547698badcfe','{"TemplateId":3033}',1,255,0,'null',ZEROBLOB(119),X'');
        """);
    await Reject(fixture.Path, fixture.Hash(), "255");
    fixture.Execute("""
        UPDATE local_item_assets SET location=0,character_id=7,slot=65;
        INSERT INTO local_shared_material_assets(instance_id,template_json,count,slot,attributes_json,raw119,detail)
            VALUES('0123456789ABCDEF1032547698BADCFE','{"TemplateId":3033}',1,363,'null',ZEROBLOB(119),X'');
        """);
    await Reject(fixture.Path, fixture.Hash(), "asset UID");
}

static async Task Reject(string path, string hash, string reason)
{
    try { await SourceSnapshotPlanner.BuildAsync(path, hash, default); }
    catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new InvalidOperationException($"Expected rejection containing {reason}");
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class Fixture : IDisposable
{
    private readonly string directory = System.IO.Path.Combine(ProtectedSqliteWorkspace.Root, "s9a1-import-test-" + Guid.NewGuid().ToString("N"));
    public string Path { get; }

    private Fixture(int? sourcePathLength)
    {
        const string filename = "sealed 雪山 #.db";
        string path = System.IO.Path.Combine(directory, filename);
        Path = sourcePathLength is int length
            ? System.IO.Path.Combine(directory, new string('x', length - path.Length) + filename)
            : path;
    }

    public static async Task<Fixture> CreateAsync(string encoding = "UTF-8", bool allModules = false, bool foundationOnly = false,
        int? sourcePathLength = null)
    {
        var fixture = new Fixture(sourcePathLength);
        Directory.CreateDirectory(fixture.directory);
        SqliteWindowsLoader.Register();
        try
        {
            using var db = fixture.Open();
            using var command = db.CreateCommand();
            command.CommandText = encoding == "UTF-8" ? "PRAGMA encoding='UTF-8'" : "PRAGMA encoding='UTF-16le'";
            command.ExecuteNonQuery();
            await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Foundation, default);
            if (foundationOnly)
                return fixture;
            if (allModules)
            {
                await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Counter, default);
                await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Adjustment, default);
            }
            await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, default);
            command.CommandText = """
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                    resource_hash,town,area,x,y,direction,state,wire_tail)
                    VALUES(7,'local',0,'雪山','雪山',0,1,1,0,'{"Values":{}}',REPLACE(HEX(ZEROBLOB(32)),'0','A'),38,1,450,234,5,0,100);
                """;
            command.ExecuteNonQuery();
            return fixture;
        }
        catch { fixture.Dispose(); throw; }
    }

    public void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    public string Hash()
    {
        using var stream = File.OpenRead(Path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = SqliteWindowsLoader.DatabasePath(Path), ForeignKeys = true, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
