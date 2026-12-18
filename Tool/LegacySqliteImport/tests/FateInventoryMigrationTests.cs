using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FateInventoryMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Common45 target v9 upgrade preserves rowid UID core detail dependencies and allocator",CommonUpgrade);
        yield return("Common45 v10 DDL failure cancellation and external FK preserve complete v9 database",CommonRollback);
        yield return("Fate schema v6 through v12 preserves complete rows auxiliary objects and allocator",CollectionUpgrade);
        yield return("Fate schema DDL fault rolls back all data and markers and rejects external FK owners",CollectionRollback);
    }

    private static async Task Initialize(HistoricalSqliteFile file)
    {
        using var db=file.Open();
        await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
    }
    private static LocalItemTemplate Common=>new(498,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64))
        {AccountCommonInventory=true};
    private static LocalItemTemplate Bag=>Common with {TemplateId=499,AccountCommonInventory=false};
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;cmd.ExecuteNonQuery();}
    private static long Scalar(SqliteConnection db,string sql)
    {using var cmd=db.CreateCommand();cmd.CommandText=sql;return Convert.ToInt64(cmd.ExecuteScalar());}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var cmd=db.CreateCommand();cmd.CommandText=sql;using var rows=cmd.ExecuteReader();var result=new List<string>();
        while(rows.Read())result.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',result);
    }
    private static string Snapshot(SqliteConnection db)=>Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")
        +Rows(db,"SELECT rowid,* FROM local_item_assets ORDER BY rowid")+Rows(db,"SELECT * FROM next_schema_modules")+Rows(db,"SELECT * FROM local_asset_sequences")
        +Rows(db,"SELECT * FROM local_entry_accounts")+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_weapon_assets")+Rows(db,"SELECT * FROM common_migration_audit");
    private static async Task SeedV9(HistoricalSqliteFile file)
    {
        using var db=file.Open();
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(9))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',9)",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',135,0,454,207,5,0,100);
            INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(73,1,'112233445566778899aabbccddeeff00','{"TemplateId":123}',4,0,121,'{"UnknownSaved":17}',randomblob(119),X'0102ff');
            CREATE TABLE common_migration_audit(uid TEXT NOT NULL);
            CREATE TRIGGER common_retained_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO common_migration_audit VALUES(NEW.instance_id); END;
            CREATE VIEW common_retained_view AS SELECT instance_id,raw119 FROM local_item_assets;
            CREATE VIEW common_dependent_view AS SELECT instance_id FROM common_retained_view;
            CREATE INDEX common_retained_index ON local_item_assets(count);
            UPDATE local_asset_sequences SET next=17;
            """);
        // These are v8 JSON facts: the new common permission does not exist in the saved template.
        string Legacy(LocalItemTemplate template)
        {var json=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(template))!.AsObject();json.Remove("AccountCommonInventory");return json.ToJsonString();}
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="""
                UPDATE local_item_assets SET template_json=$bag WHERE rowid=73;
                UPDATE local_entry_accounts SET cargo_capacity=2;
                INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(97,NULL,'22222222222222222222222222222222',$bag,9,12,1,'{"QualitySeed":0,"Durability":0}',randomblob(119),X'1122');
                INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(104,1,'33333333333333333333333333333333',$fate,1,0,123,'{"QualitySeed":0,"Durability":0}',randomblob(119),X'3344');
                """;
            cmd.Parameters.AddWithValue("$bag",Legacy(Bag));cmd.Parameters.AddWithValue("$fate",Legacy(Bag with {TemplateId=490023189}));cmd.ExecuteNonQuery();
        }
    }
    private static async Task CommonUpgrade()
    {
        using var file=new HistoricalSqliteFile();await SeedV9(file);string before;using(var db=file.Open())before=Rows(db,"SELECT rowid,* FROM local_item_assets");
        await Initialize(file);await Initialize(file);
        using var after=file.Open();Check.Equal(before,Rows(after,"SELECT rowid,* FROM local_item_assets"));
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version,Scalar(after,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(17L,Scalar(after,"SELECT next FROM local_asset_sequences"));Check.Equal(9L,Scalar(after,"SELECT revision FROM local_entry_characters"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM common_dependent_view"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('common_retained_trigger','common_retained_view','common_retained_index') AND sql NOT LIKE '%next_item_assets_v8%'"));
        Check.Equal(0L,Scalar(after,"SELECT COUNT(*) FROM local_item_assets WHERE COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)<>0"));
        Sql(after,"UPDATE local_item_assets SET count=5 WHERE location=0");Check.True(Scalar(after,"SELECT COUNT(*) FROM common_migration_audit")>=2);
        using(var cmd=after.CreateCommand())
        {
            cmd.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(NULL,$uid,$template,7,45,49,$attributes,zeroblob(119),X'')";
            cmd.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));cmd.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Common));
            cmd.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));cmd.ExecuteNonQuery();
        }
        foreach(string change in new[]{"count=0","count=1.5","count=101","count=2147483648","slot=48.5","slot=50","character_id=1","location=0,character_id=1","location=12","template_json='{}'",
            "template_json=json_set(template_json,'$.Kind',0)","template_json=json_set(template_json,'$.FateCollection',1)",
            "template_json=json_set(template_json,'$.StackLimit','invalid')","template_json=json_set(template_json,'$.AccountCommonInventory',1)"})
            Check.Throws<SqliteException>(()=>Sql(after,"UPDATE local_item_assets SET "+change+" WHERE location=45"));
        Check.Throws<SqliteException>(()=>Sql(after,"INSERT INTO local_item_assets SELECT account,character_id,'00112233445566778899aabbccddeeff',template_json,count,location,slot,attributes_json,raw119,detail FROM local_item_assets WHERE location=45"));
    }
    private static async Task CommonRollback()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();await SeedV9(file);string before;using(var db=file.Open())before=Snapshot(db);
            using var cts=new CancellationTokenSource();var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[10];
            steps[10]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);Sql(db,"UPDATE local_item_assets SET count=7 WHERE location=0",tx);
                if(cancel)cts.Cancel();else throw new InvalidOperationException("injected post-v9-DDL failure");}};
            using(var db=file.Open())
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            using(var db=file.Open())Check.Equal(before,Snapshot(db));
            await Initialize(file);
        }
        using var foreign=new HistoricalSqliteFile();await SeedV9(foreign);string original;
        using(var db=foreign.Open()){Sql(db,"CREATE TABLE external_common_owner(uid TEXT REFERENCES LOCAL_ITEM_ASSETS(instance_id));INSERT INTO external_common_owner VALUES('112233445566778899aabbccddeeff00')");original=Snapshot(db);}
        await Check.ThrowsAsync<InvalidDataException>(()=>Initialize(foreign));
        using var preserved=foreign.Open();Check.Equal(original,Snapshot(preserved));Check.Equal(1L,Scalar(preserved,"SELECT COUNT(*) FROM external_common_owner"));
    }
    private static async Task SeedV6(HistoricalSqliteFile file)
    {
        using var db=file.Open();
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(6))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',6);",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',135,0,454,207,5,0,100);
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(1,'112233445566778899aabbccddeeff00','{"TemplateId":123}',4,0,121,'{"UnknownSaved":17}',randomblob(119),X'0102ff');
            CREATE TABLE fate_migration_audit(uid TEXT NOT NULL);
            CREATE TRIGGER retained_item_audit AFTER UPDATE ON local_item_assets BEGIN INSERT INTO fate_migration_audit VALUES(NEW.instance_id); END;
            CREATE VIEW retained_item_view AS SELECT instance_id,raw119 FROM local_item_assets;
            CREATE INDEX retained_item_count ON local_item_assets(count);
            """);
    }
    private static async Task CollectionUpgrade()
    {
        using var file=new HistoricalSqliteFile();await SeedV6(file);string before;
        using(var db=file.Open())before=Rows(db,"SELECT * FROM local_item_assets");
        await Initialize(file);
        using var after=file.Open();Check.Equal(before,Rows(after,"SELECT * FROM local_item_assets"));
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version,Scalar(after,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(9L,Scalar(after,"SELECT revision FROM local_entry_characters WHERE id=1"));
        Check.Equal(1L,Scalar(after,"SELECT next FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('retained_item_audit','retained_item_view','retained_item_count') AND sql NOT LIKE '%next_item_assets_v6%'"));
        Check.Equal(before.Split('\n').Length,checked((int)Scalar(after,"SELECT COUNT(*) FROM retained_item_view")));
        Sql(after,"UPDATE local_item_assets SET count=5;");Check.Equal(1L,Scalar(after,"SELECT COUNT(*) FROM fate_migration_audit"));
    }
    private static async Task CollectionRollback()
    {
        using var file=new HistoricalSqliteFile();await SeedV6(file);string before;
        using(var db=file.Open())before=Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")+Rows(db,"SELECT * FROM local_item_assets");
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[10];
        steps[10]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);Sql(db,"UPDATE local_item_assets SET count=7",tx);throw new InvalidOperationException("injected post-DDL failure");}};
        using(var db=file.Open())await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        using(var db=file.Open())
        {
            Check.Equal(before,Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")+Rows(db,"SELECT * FROM local_item_assets"));
            Check.Equal(6L,Scalar(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
        await Initialize(file);
        using var foreign=new HistoricalSqliteFile();await SeedV6(foreign);using(var db=foreign.Open())Sql(db,"CREATE TABLE external_item_owner(uid TEXT REFERENCES local_item_assets(instance_id));");
        await Check.ThrowsAsync<InvalidDataException>(()=>Initialize(foreign));
        using var original=foreign.Open();Check.Equal(6L,Scalar(original,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
    }
}
