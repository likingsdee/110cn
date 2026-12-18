using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PersonalCargoMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Personal cargo schema14 preserves existing capacity identities bytes FK owners and compatibility objects",Upgrade);
        yield return("Personal cargo schema14 failure and cancellation roll back all DDL copied rows and version",Rollback);
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var lines=new List<string>();
        while(rows.Read())lines.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',lines);
    }
    private static string Image(SqliteConnection db)=>Rows(db,"SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name")
        +Rows(db,"SELECT * FROM next_schema_modules")+Rows(db,"SELECT rowid,* FROM local_weapon_assets")
        +Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_entry_accounts")+Rows(db,"SELECT * FROM cargo_migration_audit");
    private static async Task V13(HistoricalSqliteFile source)
    {
        using var db=source.Open();
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(13))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',13)",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,personal_capacity)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',135,0,454,207,5,0,100,40);
            INSERT INTO local_weapon_assets(rowid,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash,location,slot,raw119)
            VALUES(73,1,'112233445566778899aabbccddeeff00',123,999,40,50,1,1,'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',2,39,randomblob(119));
            CREATE TABLE cargo_migration_audit(uid TEXT NOT NULL);
            CREATE TRIGGER cargo_retained_trigger AFTER UPDATE ON local_weapon_assets BEGIN INSERT INTO cargo_migration_audit VALUES(NEW.instance_id); END;
            CREATE VIEW cargo_retained_view AS SELECT instance_id,raw119 FROM local_weapon_assets;
            CREATE VIEW cargo_dependent_view AS SELECT instance_id FROM cargo_retained_view;
            CREATE TRIGGER cargo_view_trigger INSTEAD OF DELETE ON cargo_dependent_view BEGIN
                INSERT INTO cargo_migration_audit VALUES(OLD.instance_id); END;
            CREATE INDEX cargo_retained_index ON local_weapon_assets(durability);
            """);
    }
    private static async Task Upgrade()
    {
        using var source=new HistoricalSqliteFile();
        await V13(source);
        using var db=source.Open();
        const string accountProjection="SELECT account,owner,epoch,phase,selected_id,cera,game_options,asset_revision,cargo_capacity FROM local_entry_accounts";
        string assets=Rows(db,"SELECT rowid,* FROM local_weapon_assets"),accounts=Rows(db,accountProjection),
            view=Rows(db,"SELECT * FROM cargo_retained_view");
        await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
        Check.Equal(assets,Rows(db,"SELECT rowid,* FROM local_weapon_assets"));Check.Equal(accounts,Rows(db,accountProjection));
        Check.Equal("[1]",Rows(db,"SELECT count(*) FROM local_entry_accounts WHERE oculus_guide_bindings_json='[]'"));
        Check.Equal(view,Rows(db,"SELECT * FROM cargo_retained_view"));Check.Equal("[40,40]",Rows(db,"SELECT personal_capacity,personal_capacity_100 FROM local_entry_characters"));
        Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        Sql(db,"UPDATE local_entry_characters SET personal_capacity_100=264;UPDATE local_weapon_assets SET slot=263;");
        Check.Equal("[263]",Rows(db,"SELECT slot FROM local_weapon_assets"));Check.Equal("[1]",Rows(db,"SELECT count(*) FROM cargo_migration_audit"));
        Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_entry_characters SET personal_capacity_100=265"));
        Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_weapon_assets SET slot=264"));
        Check.Equal(1,Rows(db,"SELECT instance_id FROM cargo_dependent_view").Split('\n').Length);
        Sql(db,"DELETE FROM cargo_dependent_view");Check.Equal("[2]",Rows(db,"SELECT count(*) FROM cargo_migration_audit"));
        Check.Equal("[1]",Rows(db,"SELECT count(*) FROM local_weapon_assets"));
        string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,Image(db));
    }
    private static async Task Rollback()
    {
        foreach(bool cancellation in new[]{false,true})
        {
            using var source=new HistoricalSqliteFile();
            await V13(source);
            using var db=source.Open();string before=Image(db);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[13];
            using var cts=new CancellationTokenSource();
            steps[13]=published with {Apply=async (connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancellation){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("injected after cargo migration");
            }};
            if(cancellation)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        }
    }
}
