using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class GameplayReceiptMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gameplay receipt schema32 preserves byte-exact history IDs leases balances and restart",ReceiptMigration);
        yield return("Gameplay receipt schema32 SQL failure cancellation and unknown legacy observer preserve schema31",ReceiptMigrationRollback);
    }

    private sealed class HistoricalReceiptFile : IDisposable
    {
        public string Path {get;}=ProtectedSqliteWorkspace.ReserveSpoolFile();
        public SqliteConnection Open()=>HistoricalLocalDatabaseFixture.Open(Path);
        public void Dispose()=>File.Delete(Path);
    }

    private const string VersionSql="SELECT version FROM next_schema_modules WHERE module='local-entry'";
    private const string LegacyCharacters="SELECT * FROM local_entry_characters ORDER BY id";
    private const string LegacyAccounts="SELECT * FROM local_entry_accounts";
    private const string Sequences="SELECT * FROM sqlite_sequence ORDER BY name";
    private const string Schema="SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
    private const string LegacyReceiptBytes="SELECT id,CAST(receipts_json AS BLOB) FROM local_entry_characters ORDER BY id";
    private const string ReceiptBytes="SELECT character_id,CAST(receipts_json AS BLOB) FROM local_character_receipts ORDER BY character_id";

    private static async Task SeedV31(HistoricalReceiptFile file)
    {
        using var db=file.Open();
        using(var tx=db.BeginTransaction())
        {
            // Build the published v1-v31 chain, before v32 existed. The public
            // initializer correctly refuses truncated test chains.
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(31))
                await step.Apply(db,tx,default);
            using var metadata=db.CreateCommand();metadata.Transaction=tx;metadata.CommandText="""
                CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                INSERT INTO next_schema_metadata VALUES('serve100-next',1);
                INSERT INTO next_schema_modules VALUES('local-entry',31);
                PRAGMA user_version=1;
                """;metadata.ExecuteNonQuery();tx.Commit();
        }
        using var seed=db.CreateCommand();seed.CommandText="""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json,gold,coin,receipts_json)
                VALUES(7,'local',0,'LegacyA','LEGACYA',1,100,123456,8,'{"Values":{}}',$hash,38,1,450,234,5,3,100,'{}',12345,17,$receipts),
                      (19,'local',1,'LegacyB','LEGACYB',2,99,123457,3,'{"Values":{}}',$hash,38,1,451,235,5,3,100,'{}',987,9,'{}');
            UPDATE local_entry_accounts SET owner='112233445566778899aabbccddeeff00',epoch=7,phase=$phase,selected_id=7,
                cera=900,asset_revision=3,cargo_gold=77;
            """;
        seed.Parameters.AddWithValue("$hash",new string('A',64));seed.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.TownReady);
        seed.Parameters.AddWithValue("$receipts"," \n{\"legacy:中文\":{\"Key\":\"legacy:中文\",\"Input\":\"原始\\n输入\",\"Result\":\"frozen\",\"Revision\":4,\"Grants\":[]}} \t");
        seed.ExecuteNonQuery();
    }

    private static string Rows(HistoricalReceiptFile file,string sql,string? omitColumn=null)
    {
        using var db=file.Open();using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();
        var values=new List<object?>();
        while(rows.Read())for(int i=0;i<rows.FieldCount;i++)
        {
            if(rows.GetName(i)==omitColumn)continue;
            values.Add(rows.IsDBNull(i)?null:rows.GetValue(i) is byte[] bytes?Convert.ToHexString(bytes):rows.GetValue(i));
        }
        return JsonSerializer.Serialize(values);
    }

    private static async Task ApplyV32(HistoricalReceiptFile file)
    {
        using var db=file.Open();using var transaction=db.BeginTransaction();
        var step=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Single(migration=>migration.Version==32);
        await step.Apply(db,transaction,default);
        using var marker=db.CreateCommand();marker.Transaction=transaction;
        marker.CommandText="UPDATE next_schema_modules SET version=32 WHERE module='local-entry' AND version=31";
        Check.Equal(1,marker.ExecuteNonQuery());transaction.Commit();
    }

    private static async Task ReceiptMigration()
    {
        using var file=new HistoricalReceiptFile();await SeedV31(file);
        string characters=Rows(file,LegacyCharacters,omitColumn:"receipts_json");
        string accounts=Rows(file,LegacyAccounts);
        string sequences=Rows(file,Sequences);
        string history=Rows(file,LegacyReceiptBytes);
        await ApplyV32(file);
        Check.Equal("[32]",Rows(file,VersionSql));
        Check.Equal(characters,Rows(file,LegacyCharacters,omitColumn:"receipts_json"));
        Check.Equal(accounts,Rows(file,LegacyAccounts));
        Check.Equal(sequences,Rows(file,Sequences));
        Check.Equal(history,Rows(file,ReceiptBytes));
        Check.Equal(history,Rows(file,LegacyReceiptBytes));
        Check.Equal("[\"{}\"]",Rows(file,"SELECT receipts_json FROM local_character_receipts WHERE character_id=19"));

        var store=new SqliteStateStore(file.Path);await store.InitializeLocalEntryAsync(default);
        Check.Equal(characters,Rows(file,LegacyCharacters,omitColumn:"receipts_json"));
        Check.Equal(accounts,Rows(file,LegacyAccounts,omitColumn:"hotkeys"));
        Check.Equal("[\"blob\",0,\"\"]",Rows(file,"SELECT typeof(hotkeys),length(hotkeys),hex(hotkeys) FROM local_entry_accounts"));
        Check.Equal(sequences,Rows(file,Sequences));
        Check.Equal(history,Rows(file,ReceiptBytes));
        Check.Equal(history,Rows(file,LegacyReceiptBytes));
        AssertTerminalVersion(file);
        Check.Equal("[\"ok\"]",Rows(file,"PRAGMA integrity_check"));
        Check.Equal("[\"wal\"]",Rows(file,"PRAGMA journal_mode"));
        Check.Equal("[2]",Rows(file,"PRAGMA synchronous"));
        Check.Equal("[]",Rows(file,"PRAGMA foreign_key_check"));
        var account=await store.ReadLocalEntryAsync(Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),7,default);
        var assets=await store.ReadAssetsAsync(account,default);
        Check.Equal("原始\n输入",assets.Receipts["legacy:中文"].Input);Check.Equal(12345L,assets.Gold);Check.Equal(77L,assets.AccountCargoGold);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(1),new("after-upgrade","source","frozen"));
        LocalAccountSnapshot savedAccount;LocalAssetsSnapshot savedAssets;
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,default))
        {
            savedAccount=write.ProposedAccount;savedAssets=write.ProposedAssets;write.Commit();
        }
        Check.Equal(12346L,savedAssets.Gold);Check.Equal(77L,savedAssets.AccountCargoGold);
        Check.Equal("原始\n输入",savedAssets.Receipts["legacy:中文"].Input);
        Check.Equal("frozen",savedAssets.Receipts["after-upgrade"].Result);
        var cold=new SqliteStateStore(file.Path);
        Check.True(LocalItemRules.SameAssets(savedAssets,await cold.ReadAssetsAsync(savedAccount,default)));
        await cold.InitializeLocalEntryAsync(default);
        Check.True(LocalItemRules.SameAssets(savedAssets,await store.ReadAssetsAsync(savedAccount,default)));
        Check.Equal(history,Rows(file,LegacyReceiptBytes));
        using var db=file.Open();using var legacy=db.CreateCommand();legacy.CommandText="UPDATE local_entry_characters SET receipts_json='{}' WHERE id=7";
        Check.Throws<SqliteException>(()=>legacy.ExecuteNonQuery());
    }

    private static async Task ReceiptMigrationRollback()
    {
        using var file=new HistoricalReceiptFile();await SeedV31(file);
        string before=Rows(file,LegacyCharacters),accounts=Rows(file,LegacyAccounts),schema=Rows(file,Schema);
        string sequences=Rows(file,Sequences),history=Rows(file,LegacyReceiptBytes);
        var published=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry);
        foreach(int version in new[]{32,published[^1].Version}.Distinct())
        foreach(bool cancel in new[]{false,true})
        {
            var steps=published.ToArray();
            int index=Array.FindIndex(steps,migration=>migration.Version==version);
            var step=steps[index];
            using var cancellation=new CancellationTokenSource();
            bool applied=false;
            steps[index]=step with {Apply=async(db,tx,token)=>
            {
                await step.Apply(db,tx,token);applied=true;
                if(cancel){cancellation.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("receipt upgrade rollback");
            }};
            using(var db=file.Open())
            {
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cancellation.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            }
            Check.True(applied,"The selected migration did not reach its post-DDL fault");
            Check.Equal(before,Rows(file,LegacyCharacters));
            Check.Equal(accounts,Rows(file,LegacyAccounts));
            Check.Equal(schema,Rows(file,Schema));
            Check.Equal(sequences,Rows(file,Sequences));
            Check.Equal(history,Rows(file,LegacyReceiptBytes));
            Check.Equal("[31]",Rows(file,VersionSql));
            Check.Equal("[0]",Rows(file,"SELECT count(*) FROM sqlite_schema WHERE name='local_character_receipts' OR name LIKE 'next_%receipts_%'"));
        }
        using(var db=file.Open())using(var command=db.CreateCommand())
        {command.CommandText="CREATE TRIGGER legacy_receipt_observer AFTER UPDATE OF receipts_json ON local_entry_characters BEGIN SELECT NEW.receipts_json; END";command.ExecuteNonQuery();}
        var store=new SqliteStateStore(file.Path);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.InitializeLocalEntryAsync(default));
        Check.Equal(before,Rows(file,LegacyCharacters));
        Check.Equal(accounts,Rows(file,LegacyAccounts));
        Check.Equal("[31]",Rows(file,VersionSql));
        using(var db=file.Open())using(var command=db.CreateCommand())
        {command.CommandText="DROP TRIGGER legacy_receipt_observer";command.ExecuteNonQuery();}
        await store.InitializeLocalEntryAsync(default);
        AssertTerminalVersion(file);
        Check.Equal(history,Rows(file,ReceiptBytes));
        Check.Equal("[\"ok\"]",Rows(file,"PRAGMA integrity_check"));
        Check.Equal("[]",Rows(file,"PRAGMA foreign_key_check"));
    }

    private static void AssertTerminalVersion(HistoricalReceiptFile file)
        =>Check.Equal(JsonSerializer.Serialize(new[]{SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version}),Rows(file,VersionSql));
}
