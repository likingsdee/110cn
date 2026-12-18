using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ItemQuickSlotMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quick-slot schema25 preserves weapon and exchange rowids complete bytes auxiliary objects and permits only widened slots",Upgrade);
        yield return("Quick-slot schema25 failure and cancellation roll back both table rebuilds rows objects and version",FailureAndCancellation);
        yield return("Quick-slot schema25 refuses external weapon or receipt FK owners without modifying their facts",ExternalOwner);
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var lines=new List<string>();
        while(rows.Read())lines.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',lines);
    }
    internal static string Image(SqliteConnection db)
    {
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";using var rows=read.ExecuteReader();
            while(rows.Read())tables.Add(rows.GetString(0));
        }
        return Rows(db,"PRAGMA user_version")+Rows(db,"SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name")+
            string.Join('\n',tables.Select(table=>Rows(db,"SELECT rowid,* FROM \""+table.Replace("\"","\"\"")+"\" ORDER BY rowid")));
    }
    private static void Receipt(SqliteConnection db,long rowid,int product,int period,string key,int slot,long revision)
    {
        string hash=new('A',64);
        var item=new{TemplateId=product,Kind=2,FirstBagSlot=65,LastBagSlot=120,ResourceHash=hash};
        var material=new{TemplateId=490023498,Kind=2,AccountCommonInventory=true,ResourceHash=hash};
        int cost=product==490023504?300:15;
        var input=new{Offer=new{Product=item,Material=material,Period=period,Cost=cost,SourceExpiration="2030-11-11 06:00:00"},
            PeriodKey=key,PlannedAt=1,ResourceHash=hash,Request=new{Template=product,Count=1,Npc=400001285,Shop=400000197},
            Shop=new{Npc=400001285,Shop=400000197,Town=38,Area=1}};
        var result=new{Template=item,Material=material,Count=1,Cost=cost};
        var grants=new[]{new{InstanceId=Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),TemplateId=product,Location=0,Slot=slot,Granted=1}};
        using var insert=db.CreateCommand();insert.CommandText="""
            INSERT INTO local_fate_exchange_purchases(rowid,account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
            VALUES($rowid,'local',4171,$product,$period,$key,1,1,$revision,9,$receipt,$input,$result,$grants);
            """;
        insert.Parameters.AddWithValue("$rowid",rowid);insert.Parameters.AddWithValue("$product",product);insert.Parameters.AddWithValue("$period",period);
        insert.Parameters.AddWithValue("$key",key);insert.Parameters.AddWithValue("$revision",revision);
        insert.Parameters.AddWithValue("$receipt",$"fate-exchange:4171:{product}:{period}:{key}");
        insert.Parameters.AddWithValue("$input",JsonSerializer.Serialize(input));insert.Parameters.AddWithValue("$result",JsonSerializer.Serialize(result));
        insert.Parameters.AddWithValue("$grants",JsonSerializer.Serialize(grants));insert.ExecuteNonQuery();
    }
    internal static async Task V24(HistoricalSqliteFile file)
    {
        using var db=file.Open();
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(24))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',24)",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,1,454,207,5,0,100);
            INSERT INTO local_weapon_assets(rowid,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,
                resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json)
            VALUES(73,1,'112233445566778899aabbccddeeff00',123,999,40,50,1,1,'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',0,9,
                randomblob(119),'{"FutureFact":"保留"}',X'0102ff','{"FutureQualification":true}'),
                (74,1,'222233445566778899aabbccddeeff00',124,888,30,50,1,1,'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',3,12,
                randomblob(119),'null',X'1234','null');
            """);
        Receipt(db,147,490023504,0,"",65,1);
        Sql(db,"""
            CREATE TABLE quickslots_migration_audit(kind TEXT NOT NULL,uid TEXT NOT NULL);
            CREATE INDEX quickslots_weapon_index ON local_weapon_assets(durability);
            CREATE INDEX quickslots_receipt_index ON local_fate_exchange_purchases(buyer_character_id);
            CREATE TRIGGER quickslots_weapon_trigger AFTER UPDATE ON local_weapon_assets BEGIN
                INSERT INTO quickslots_migration_audit VALUES('weapon',NEW.instance_id); END;
            CREATE TRIGGER quickslots_receipt_trigger AFTER INSERT ON local_fate_exchange_purchases BEGIN
                INSERT INTO quickslots_migration_audit VALUES('receipt',NEW.receipt_key); END;
            CREATE VIEW quickslots_retained_view AS SELECT instance_id,raw119 FROM local_weapon_assets;
            CREATE VIEW quickslots_indirect_view AS SELECT instance_id FROM quickslots_retained_view;
            CREATE TRIGGER quickslots_view_trigger INSTEAD OF DELETE ON quickslots_indirect_view BEGIN
                INSERT INTO quickslots_migration_audit VALUES('view',OLD.instance_id); END;
            CREATE VIEW quickslots_receipt_view AS SELECT rowid,receipt_input_json,receipt_result_json,receipt_grants_json FROM local_fate_exchange_purchases;
            """);
    }
    private static async Task Upgrade()
    {
        using var file=new HistoricalSqliteFile();await V24(file);using var db=file.Open();
        string weapons=Rows(db,"SELECT rowid,* FROM local_weapon_assets ORDER BY rowid"),receipts=Rows(db,"SELECT rowid,* FROM local_fate_exchange_purchases ORDER BY rowid"),
            account=Rows(db,"SELECT * FROM local_entry_accounts"),character=Rows(db,"SELECT * FROM local_entry_characters"),
            objects=Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'quickslots_*' ORDER BY type,name");
        // Isolate the published v25 rebuild for exact before/after conservation checks.
        using(var tx=db.BeginTransaction())
        {
            await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[24].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=25 WHERE module='local-entry'",tx);tx.Commit();
        }
        Check.Equal(weapons,Rows(db,"SELECT rowid,* FROM local_weapon_assets ORDER BY rowid"));
        Check.Equal(receipts,Rows(db,"SELECT rowid,* FROM local_fate_exchange_purchases ORDER BY rowid"));
        Check.Equal(account,Rows(db,"SELECT * FROM local_entry_accounts"));Check.Equal(character,Rows(db,"SELECT * FROM local_entry_characters"));
        Check.Equal(objects,Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'quickslots_*' ORDER BY type,name"));
        Check.Equal("[0]",Rows(db,"SELECT count(*) FROM quickslots_migration_audit"));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        foreach(int slot in Enumerable.Range(3,6))
        {
            Sql(db,$"UPDATE local_weapon_assets SET slot={slot} WHERE rowid=73");
            Receipt(db,150+slot,490023506,1,$"202610{slot:00}",slot,slot);
        }
        Sql(db,"UPDATE local_weapon_assets SET slot=64 WHERE rowid=73");Receipt(db,170,490023506,1,"20261020",120,20);
        foreach(int slot in new[]{0,1,2,65,121})Check.Throws<SqliteException>(()=>Sql(db,$"UPDATE local_weapon_assets SET slot={slot} WHERE rowid=73"));
        foreach(int slot in new[]{0,1,2,9,64,121})Check.Throws<SqliteException>(()=>Receipt(db,200+slot,490023506,1,"20261101",slot,200+slot));
        Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_weapon_assets SET slot=3 WHERE rowid=74"));
        Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_fate_exchange_purchases SET purchased=1 WHERE rowid=147"));
        Check.Throws<SqliteException>(()=>Sql(db,"DELETE FROM local_fate_exchange_purchases WHERE rowid=147"));
        Check.Equal("[7]",Rows(db,"SELECT count(*) FROM quickslots_migration_audit WHERE kind='weapon'"));
        Check.Equal("[7]",Rows(db,"SELECT count(*) FROM quickslots_migration_audit WHERE kind='receipt'"));
        Sql(db,"DELETE FROM quickslots_indirect_view WHERE instance_id='112233445566778899aabbccddeeff00'");
        Check.Equal("[1]",Rows(db,"SELECT count(*) FROM quickslots_migration_audit WHERE kind='view'"));
        Check.Equal("[2]",Rows(db,"SELECT count(*) FROM local_weapon_assets"));
        // Complete the current chain, including the additive avatar gauge, then verify idempotence.
        await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
        Check.Equal("[0]",Rows(db,"SELECT unique_avatar_gauge FROM local_entry_accounts"));
        string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,Image(db));
    }
    private static async Task FailureAndCancellation()
    {
        foreach(bool cancellation in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();await V24(file);using var db=file.Open();string before=Image(db);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[24];using var cts=new CancellationTokenSource();
            steps[24]=published with {Apply=async(connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancellation){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("injected after quick-slot table rebuilds");
            }};
            if(cancellation)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            Check.Equal($"[{SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Last().Version}]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
    }
    private static async Task ExternalOwner()
    {
        foreach(string table in new[]{"local_weapon_assets","local_fate_exchange_purchases"})
        {
            using var file=new HistoricalSqliteFile();await V24(file);using var db=file.Open();
            Sql(db,table=="local_weapon_assets"
                ?"CREATE TABLE quickslots_external(uid TEXT REFERENCES local_weapon_assets(instance_id));INSERT INTO quickslots_external VALUES('112233445566778899aabbccddeeff00');"
                :"CREATE TABLE quickslots_external(account TEXT,receipt TEXT,FOREIGN KEY(account,receipt) REFERENCES local_fate_exchange_purchases(account,receipt_key));INSERT INTO quickslots_external VALUES('local','fate-exchange:4171:490023504:0:');");
            string before=Image(db);
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(before,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        }
    }
}
