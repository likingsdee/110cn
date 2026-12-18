using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class OculusGuideBindingMigrationTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Oculus legacy branch schema14 and schema23 merge into canonical schema24 atomically and retain deleted-character bindings", LegacyBranchMigration);
        yield return ("Oculus mainline v22 and v23 migration preserves treasure gauge and revisions while backfilling guide admissions without rewarding", MainlineMigration);
    }

    // Fixed v2 admission from the synthetic guide path. The three historical
    // receipt rows share its exact input, including the day and week tickets.
    private const string EntryInput = """
        {"Policy":"OfficialSharedOculusEntryCnSchedule/v2","Owner":"1c4592e9-c715-4409-9877-8281a57b0407","Epoch":2,"CharacterId":1,"SelectionGeneration":1,"RunId":"b724f2f0-520c-41a4-a081-ff1f8d618bf0","Mode":2,"Dungeon":400000389,"ModeHash":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","DungeonHash":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","Maze":0,"Seed":1044512077,"ActorFirst":402,"StartX":0,"StartY":0,"StartMap":100,"EnteredAt":"2026-10-18T04:00:00+00:00","Day":20261018,"Week":20261015,"DailyOrdinal":1,"WeeklyOrdinal":1,"DailyLimit":1,"WeeklyLimit":2,"FatigueCost":30,"FatigueBefore":60,"FatigueAfter":30,"DailyTicket":1,"WeeklyTicket":1}
        """;
    private const string RunKey = "oculus-entry:run:b724f2f0520c41a4a081ff1f8d618bf0";
    private const string DayKey = "oculus-entry:day:100000007:20261018:1";
    private const string WeekKey = "oculus-entry:week:100000007:20261015:1";
    private const string VersionSql = "SELECT version FROM next_schema_modules WHERE module='local-entry'";
    private const string BindingSql = "SELECT oculus_guide_bindings_json FROM local_entry_accounts WHERE account='local'";
    private static readonly LocalOculusGuideBinding Binding = new(20261015, 1, EntryInput);
    private static readonly IReadOnlyList<SqliteSchemaMigration> Steps = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry);

    private sealed class Database : IDisposable
    {
        public string Path { get; } = ProtectedSqliteWorkspace.ReserveSpoolFile();
        public SqliteConnection Open() => HistoricalLocalDatabaseFixture.Open(Path);
        public void Dispose() => File.Delete(Path);
    }

    private static async Task BuildHistorical(Database file, int version, string? legacyBinding = null)
    {
        using var db = file.Open();
        using var transaction = db.BeginTransaction();
        int mainlineVersion = legacyBinding is null ? version : version - 1;
        foreach (var step in Steps.Take(mainlineVersion))
            await step.Apply(db, transaction, default);
        if (legacyBinding is not null)
            await Steps.Single(step => step.Version == 24).Apply(db, transaction, default);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
            CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
            INSERT INTO next_schema_metadata VALUES('serve100-next',1);
            INSERT INTO next_schema_modules VALUES('local-entry',$version);
            PRAGMA user_version=1;
            """;
        command.Parameters.AddWithValue("$version", version);
        command.ExecuteNonQuery();
        if (legacyBinding is not null)
        {
            command.CommandText = "UPDATE local_entry_accounts SET oculus_guide_bindings_json=$bindings WHERE account='local'";
            command.Parameters.AddWithValue("$bindings", legacyBinding);
            Check.Equal(1, command.ExecuteNonQuery());
        }
        transaction.Commit();
    }

    private static async Task LegacyBranchMigration()
    {
        string bindings = JsonSerializer.Serialize(new[] { Binding });
        foreach (int version in new[] { 14, 23 })
        foreach (bool fail in new[] { true, false })
        {
            using var file = new Database();
            await BuildHistorical(file, version, bindings);
            using (var db = file.Open())
            {
                await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Counter, default);
                Check.Equal((long)version, Scalar<long>(db, VersionSql));
                Check.Equal(bindings, Scalar<string>(db, BindingSql));
                Check.Equal(0L, Scalar<long>(db, "SELECT COUNT(*) FROM local_entry_characters"));
            }
            string before = Image(file);
            if (fail)
            {
                var injected = Steps.ToArray();
                int index = Array.FindIndex(injected, step => step.Version == 24);
                var published = injected[index];
                var fault = new InvalidOperationException("legacy Oculus migration injected failure");
                injected[index] = published with
                {
                    Apply = async (db, transaction, token) =>
                    {
                        await published.Apply(db, transaction, token);
                        throw fault;
                    }
                };
                using (var db = file.Open())
                    await Check.ThrowsAsync<InvalidOperationException>(async () =>
                    {
                        try { await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, injected, default); }
                        catch (InvalidOperationException error) { Check.True(ReferenceEquals(fault, error)); throw; }
                    });
                Check.Equal(before, Image(file));
            }
            await new SqliteStateStore(file.Path).InitializeLocalEntryAsync(default);
            using (var db = file.Open())
            {
                Check.Equal((long)Steps[^1].Version, Scalar<long>(db, VersionSql));
                Check.Equal(bindings, Scalar<string>(db, BindingSql));
                Check.Equal(0L, Scalar<long>(db, "SELECT COUNT(*) FROM local_entry_characters"));
            }
            await AssertReplay(file);
        }
    }

    private static async Task MainlineMigration()
    {
        var receipts = new[] { RunKey, DayKey, WeekKey }.ToDictionary(key => key,
            key => new LocalRewardReceipt(key, EntryInput, "admitted", 13));
        string rawReceipts = " \n" + JsonSerializer.Serialize(receipts) + "\t";
        var profile = new LocalGameplayProfile([], new(0,321,12,0,30,156,20261018,100,80),
            LocalQuestState.Empty with { Cleared = LocalQuestState.Empty.Cleared.Add(12167, 1) }, true);
        foreach (int version in new[] { 22, 23 })
        {
            using var file = new Database();
            await BuildHistorical(file, version);
            uint gauge = version == 23 ? 137U : 0;
            long gold = version == 23 ? 117L : 0L, coin = version == 23 ? 3L : 0L;
            using (var db = file.Open())
            {
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    UPDATE local_entry_accounts SET owner=NULL,epoch=2,phase=2,selected_id=NULL,asset_revision=1 WHERE account='local';
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                        stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json,gold,coin,receipts_json)
                    VALUES(1,'local',0,'OculusTcp','oculustcp',0,100,1,13,'{"Values":{}}',$hash,81,1,700,260,5,0,100,$profile,$gold,$coin,$receipts);
                    """ + (version == 23 ? "UPDATE local_entry_accounts SET treasure_gauge=$gauge WHERE account='local';" : "");
                seed.Parameters.AddWithValue("$hash", new string('B', 64));
                seed.Parameters.AddWithValue("$profile", JsonSerializer.Serialize(profile));
                seed.Parameters.AddWithValue("$gold", gold);
                seed.Parameters.AddWithValue("$coin", coin);
                seed.Parameters.AddWithValue("$receipts", rawReceipts);
                if (version == 23) seed.Parameters.AddWithValue("$gauge", gauge);
                seed.ExecuteNonQuery();
                Check.Equal((long)version, Scalar<long>(db, VersionSql));
                Check.Equal(0L, Scalar<long>(db, "SELECT COUNT(*) FROM sqlite_schema WHERE name='local_character_receipts'"));
                Check.Bytes(Encoding.UTF8.GetBytes(rawReceipts),
                    Scalar<byte[]>(db, "SELECT CAST(receipts_json AS BLOB) FROM local_entry_characters WHERE id=1"));
            }

            var store = new SqliteStateStore(file.Path);
            await store.InitializeLocalEntryAsync(default);
            using (var db = file.Open())
            {
                Check.Equal((long)Steps[^1].Version, Scalar<long>(db, VersionSql));
                Check.Bytes(Encoding.UTF8.GetBytes(rawReceipts),
                    Scalar<byte[]>(db, "SELECT CAST(receipts_json AS BLOB) FROM local_character_receipts WHERE character_id=1"));
                Check.Equal(JsonSerializer.Serialize(new[] { Binding with { Legacy = true } }), Scalar<string>(db, BindingSql));
            }

            LocalAccountSnapshot account;
            using (var login = await store.PrepareLoginAsync(Guid.NewGuid(), default))
            { login.Commit(); account = login.Proposed; }
            using (var select = await store.PrepareSaveAsync(account,
                account with { Selected = account.Characters.Single(), Phase = LocalEntryPhase.TownReady }, false, default))
            { select.Commit(); account = select.Proposed; }
            var cold = new SqliteStateStore(file.Path);
            var reloaded = await cold.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, default);
            var actual = await cold.ReadAssetsAsync(reloaded, default);
            Check.Equal(1L, actual.AccountRevision);
            Check.Equal(13L, reloaded.Selected!.Revision);
            Check.Equal((ushort)30, reloaded.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(gauge, actual.TreasureGauge);
            Check.Equal(Binding with { Legacy = true }, actual.OculusGuideBindings.Single());
            Check.Equal(receipts.Count, actual.Receipts.Count);
            foreach (var (key, receipt) in receipts)
                Check.True(LocalItemRules.SameReceipt(receipt, actual.Receipts[key]));
            Check.Equal(gold, actual.Gold);
            Check.Equal(coin, actual.Coin);
            await AssertReplay(file);
        }
    }

    private static async Task AssertReplay(Database file)
    {
        string before = Image(file);
        await new SqliteStateStore(file.Path).InitializeLocalEntryAsync(default);
        Check.Equal(before, Image(file));
    }

    private static T Scalar<T>(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return (T)command.ExecuteScalar()!;
    }

    private static string Image(Database file)
    {
        using var db = file.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";
        var tables = new List<string> { "sqlite_schema" };
        using (var reader = command.ExecuteReader())
            while (reader.Read()) tables.Add(reader.GetString(0));
        var result = new List<object>();
        foreach (string table in tables)
        {
            command.CommandText = "SELECT * FROM \"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read()) rows.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount)
                .Select(column => reader.IsDBNull(column) ? null : reader.GetValue(column)).ToArray()));
            rows.Sort(StringComparer.Ordinal);
            result.Add(new { Table = table, Rows = rows });
        }
        return JsonSerializer.Serialize(result);
    }
}
