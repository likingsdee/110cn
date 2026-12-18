using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class FateExchangeMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate exchange schema13 appends empty ledger preserving complete v12 data and objects",Upgrade);
        yield return("Fate exchange schema13 DDL fault cancellation and protected definition rejection preserve database",MigrationFailures);
    }

    private static LocalItemTemplate Material=>new(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,new string('C',64))
        {AccountCommonInventory=true};

    private sealed class HistoricalExchangeFile : IDisposable
    {
        public string Path {get;}=ProtectedSqliteWorkspace.ReserveSpoolFile();
        public SqliteConnection Open()=>HistoricalLocalDatabaseFixture.Open(Path);
        public void Dispose()=>File.Delete(Path);
    }

    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? transaction=null)
    {using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText=sql;command.ExecuteNonQuery();}
    private static void Sql(HistoricalExchangeFile file,string sql){using var db=file.Open();Sql(db,sql);}
    private static long Number(HistoricalExchangeFile file,string sql)
    {using var db=file.Open();using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<string>();
        while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        return string.Join('\n',rows);
    }
    private static string Durable(HistoricalExchangeFile file,bool schema=false)
    {
        using var db=file.Open();var rows=new List<string>();
        if(schema)rows.Add(Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name"));
        foreach(string table in new[]{"local_entry_accounts","local_entry_characters","local_weapon_assets","local_item_assets","local_asset_sequences","next_schema_modules"})
            rows.Add(Rows(db,"SELECT rowid,* FROM "+table+" ORDER BY rowid"));
        if(Number(file,"SELECT COUNT(*) FROM sqlite_schema WHERE name='local_fate_exchange_purchases'")!=0)
            rows.Add(Rows(db,"SELECT rowid,* FROM local_fate_exchange_purchases ORDER BY rowid"));
        return string.Join('\n',rows);
    }
    private static async Task SeedV12(HistoricalExchangeFile file)
    {
        using var db=file.Open();
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var transaction=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(12))await step.Apply(db,transaction,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',12)",transaction);transaction.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail,receipts_json)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,1,454,207,5,0,100,
                '{"fate-exchange:4171:490023504:0:":{"Key":"fate-exchange:4171:490023504:0:","Input":"old-role-only","Result":"not-account-evidence","Revision":9,"Grants":[]}}');
            INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json)
            VALUES(1,'112233445566778899aabbccddeeff00',123,17,50,50,1,65535,
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',0,9,randomblob(119),'null',X'0102ff',
                '{"Verified":true,"Jobs":[{"Job":0,"Skill":1}]}');
            CREATE TABLE exchange_retained_owner(uid TEXT REFERENCES local_weapon_assets(instance_id));
            INSERT INTO exchange_retained_owner VALUES('112233445566778899aabbccddeeff00');
            CREATE VIEW exchange_retained_view AS SELECT instance_id,raw119,weapon_qualification_json FROM local_weapon_assets;
            CREATE INDEX exchange_retained_index ON local_weapon_assets(template_id);
            CREATE TABLE exchange_audit(uid TEXT NOT NULL);
            CREATE TRIGGER exchange_retained_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO exchange_audit VALUES(NEW.instance_id); END;
            UPDATE local_asset_sequences SET next=17;
            UPDATE local_entry_accounts SET asset_revision=7,cera=31;
            """);
        using var insert=db.CreateCommand();insert.CommandText="""
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(NULL,'22222222222222222222222222222222',$template,1000,45,49,$attributes,randomblob(119),X'1122');
            """;
        insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Material));insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));insert.ExecuteNonQuery();
    }

    private static async Task ApplyFateSchema13(HistoricalExchangeFile file)
    {
        using var db = file.Open();
        using var transaction = db.BeginTransaction();
        var step = SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Single(step => step.Version == 13);
        await step.Apply(db, transaction, default);
        Sql(db, "UPDATE next_schema_modules SET version=13 WHERE module='local-entry' AND version=12", transaction);
        transaction.Commit();
    }

    private static async Task Upgrade()
    {
        const string accountSql="SELECT account,owner,epoch,phase,selected_id,cera,asset_revision,cargo_capacity,game_options FROM local_entry_accounts";
        using var file=new HistoricalExchangeFile();await SeedV12(file);string before;using(var db=file.Open())before=Rows(db,"SELECT rowid,* FROM local_weapon_assets")+Rows(db,"SELECT rowid,* FROM local_item_assets")
            +Rows(db,accountSql)+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_asset_sequences");
        await ApplyFateSchema13(file);
        using(var db=file.Open())
        {
            Check.Equal(before,Rows(db,"SELECT rowid,* FROM local_weapon_assets")+Rows(db,"SELECT rowid,* FROM local_item_assets")
                +Rows(db,accountSql)+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_asset_sequences"));
            Check.Equal(1,Rows(db,"PRAGMA foreign_key_list('local_fate_exchange_purchases')").Split('\n').Length);
            Check.True(Rows(db,"PRAGMA foreign_key_list('local_fate_exchange_purchases')").Contains("local_entry_accounts"));
        }
        Check.Equal(13L, Number(file, "SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(1L, Number(file, "SELECT COUNT(*) FROM exchange_retained_owner"));
        Check.Equal(3L,Number(file,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('exchange_retained_view','exchange_retained_index','exchange_retained_trigger')"));
        // v14 intentionally refuses external weapon FKs before rebuilding the
        // weapon table. The synthetic v13 preservation witness has served its purpose.
        Sql(file, "DROP TABLE exchange_retained_owner");
        var store=new SqliteStateStore(file.Path);await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count,Number(file,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(1L,Number(file,"SELECT COUNT(*) FROM local_entry_accounts WHERE oculus_guide_bindings_json='[]'"));
        Check.Equal(0L,Number(file,"SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        Check.Equal(3L,Number(file,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('exchange_retained_view','exchange_retained_index','exchange_retained_trigger')"));
        using var login=await store.PrepareLoginAsync(Guid.NewGuid(),default);login.Commit();
        Check.True(login.Proposed.Selected is null);Check.Equal(0L,login.Proposed.Exchange.Total);
        Check.Equal(0,login.Proposed.Exchange.Latest.Length);Check.Equal(7L,login.Proposed.AssetRevision);
    }
    private static async Task MigrationFailures()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalExchangeFile();await SeedV12(file);string before=Durable(file,true);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[12];
            steps[12]=published with {Apply=async(db,transaction,token)=>{await published.Apply(db,transaction,token);
                Sql(db,"UPDATE local_asset_sequences SET next=23",transaction);if(cancel)cts.Cancel();else throw new InvalidOperationException("injected after schema13 DDL");}};
            using(var db=file.Open())
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Durable(file,true));
            await ApplyFateSchema13(file);
            Check.Equal(13L, Number(file, "SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(0L, Number(file, "SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        }
        foreach(string trigger in new[]{"next_fate_exchange_no_update","next_fate_exchange_no_delete"})
        {
            using var file=new HistoricalExchangeFile();var store=new SqliteStateStore(file.Path);await store.InitializeLocalEntryAsync(default);
            string operation=trigger.EndsWith("update",StringComparison.Ordinal)?"UPDATE":"DELETE";
            Sql(file,"DROP TRIGGER "+trigger+";CREATE TRIGGER "+trigger+" BEFORE "+operation+" ON local_fate_exchange_purchases BEGIN SELECT 1; END;");
            string before=Durable(file,true);await Check.ThrowsAsync<InvalidDataException>(()=>store.InitializeLocalEntryAsync(default));Check.Equal(before,Durable(file,true));
        }
        using var future=new HistoricalExchangeFile();var futureStore=new SqliteStateStore(future.Path);await futureStore.InitializeLocalEntryAsync(default);
        int futureVersion=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count+1;
        Sql(future,"UPDATE next_schema_modules SET version="+futureVersion+" WHERE module='local-entry'");string unchanged=Durable(future,true);
        await Check.ThrowsAsync<InvalidDataException>(()=>futureStore.InitializeLocalEntryAsync(default));Check.Equal(unchanged,Durable(future,true));
    }
}
