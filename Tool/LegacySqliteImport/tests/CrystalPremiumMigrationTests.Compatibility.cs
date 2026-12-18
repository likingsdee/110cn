using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CrystalPremiumMigrationTests
{
    // 0: main25; 1: main26; 2: deployed Crystal-only26;
    // 3: main27 with avatar gauge; 4: published old27 with main26 + Crystal.
    private static async Task<SqliteConnection> MigrationStart(HistoricalSqliteFile file,int mode)
    {
        var db=await V25(file);
        try
        {
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry);
            if(mode!=0)
            {
                using var tx=db.BeginTransaction();
                if(mode!=2)await steps.Single(step=>step.Version==26).Apply(db,tx,default);
                if(mode==3)await steps.Single(step=>step.Version==27).Apply(db,tx,default);
                if(mode is 2 or 4)await steps.Single(step=>step.Version==28).Apply(db,tx,default);
                Sql(db,"UPDATE next_schema_modules SET version="+(mode>=3?27:26)+" WHERE module='local-entry'",tx);tx.Commit();
                if(mode is 2 or 4)Sql(db,"INSERT INTO local_account_premium(rowid,account,premium_type,expires_at) VALUES(103,'local',97,1800000097);DELETE FROM crystal_audit;");
                if(mode!=2)Sql(db,"UPDATE local_weapon_assets SET maximum_durability=0,durability=0 WHERE rowid=73;DELETE FROM quickslots_migration_audit;");
                if(mode==3)Sql(db,"UPDATE local_entry_accounts SET unique_avatar_gauge=593");
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    // Compare all pre-existing account facts. Later published columns have their
    // own migration assertions and must not change this historical projection.
    private static string AccountFacts(SqliteConnection db)
    {
        var columns=new List<string>();
        using(var command=db.CreateCommand())
        {
            command.CommandText="PRAGMA table_info(local_entry_accounts)";using var rows=command.ExecuteReader();
            while(rows.Read())if(rows.GetString(1) is not ("unique_avatar_gauge" or "character_slot_expansion" or "cargo_gold" or "hotkeys"))
                columns.Add("\""+rows.GetString(1).Replace("\"","\"\"")+"\"");
        }
        return Rows(db,"SELECT rowid,"+string.Join(',',columns)+" FROM local_entry_accounts ORDER BY rowid");
    }
    private static string BusinessRows(SqliteConnection db)
    {
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' AND name NOT GLOB 'next_schema_*' AND name<>'local_character_receipts' ORDER BY name";
            using var rows=read.ExecuteReader();while(rows.Read())tables.Add(rows.GetString(0));
        }
        return string.Join('\n',tables.Select(table=>table=="local_entry_accounts"?AccountFacts(db):table=="local_entry_characters"?CharacterFacts(db):Rows(db,"SELECT rowid,* FROM \""+table.Replace("\"","\"\"")+"\" ORDER BY rowid")).Where(rows=>rows.Length!=0));
    }
    private static string CharacterFacts(SqliteConnection db)
    {
        bool split=Rows(db,"SELECT name FROM sqlite_schema WHERE name='local_character_receipts'").Length!=0;
        var columns=new List<string>();
        using(var command=db.CreateCommand())
        {
            command.CommandText="PRAGMA table_info(local_entry_characters)";using var rows=command.ExecuteReader();
            while(rows.Read())columns.Add(split&&rows.GetString(1)=="receipts_json"
                ?"(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=c.id)"
                :"c.\""+rows.GetString(1).Replace("\"","\"\"")+"\"");
        }
        return Rows(db,"SELECT c.rowid,"+string.Join(',',columns)+" FROM local_entry_characters c ORDER BY c.rowid");
    }
    private static async Task MigrationCompatibility()
    {
        foreach(int mode in new[]{0,1,2,3,4})
        {
            using var file=new HistoricalSqliteFile();using var db=await MigrationStart(file,mode);
            if(mode is 2 or 4)
            {
                // Other module initialization validates the exact legacy catalog read-only.
                string facts=BusinessRows(db);
                await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.Foundation,default);
                Check.Equal(mode==2?"[26]":"[27]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
                Check.Equal(facts,BusinessRows(db));
                string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.Foundation,default);
                Check.Equal(stable,Image(db));
            }
            string before=BusinessRows(db),objects=Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' OR name GLOB 'quickslots_*' ORDER BY type,name");
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            Check.Equal("["+SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count+"]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(before,BusinessRows(db));
            Check.Equal("[0,\"blob\"]",Rows(db,"SELECT length(hotkeys),typeof(hotkeys) FROM local_entry_accounts"));
            Check.Equal(mode==3?"[593]":"[0]",Rows(db,"SELECT unique_avatar_gauge FROM local_entry_accounts"));
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_entry_accounts SET unique_avatar_gauge=1001"));
            Check.Equal(objects,Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' OR name GLOB 'quickslots_*' ORDER BY type,name"));
            Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            if(mode is 2 or 4)Check.Equal("[103,\"local\",97,1800000097]",Rows(db,"SELECT rowid,* FROM local_account_premium WHERE premium_type=97"));
            else Sql(db,"INSERT INTO local_account_premium VALUES('local',97,1800000097)");
            Sql(db,"UPDATE local_weapon_assets SET maximum_durability=0,durability=0 WHERE rowid=73");
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_weapon_assets SET durability=1 WHERE rowid=73"));
            Check.Throws<SqliteException>(()=>Sql(db,"INSERT INTO local_account_premium VALUES('local',98,1)"));
            string after=Image(db);db.Close();db.Open();
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Image(db));
        }
    }
    private static async Task MigrationCompatibilityFailure()
    {
        foreach(int mode in new[]{1,2,3,4})
        foreach(int failingVersion in mode==2?new[]{26,27}:mode==4?new[]{27}:new[]{28})
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();using var db=await MigrationStart(file,mode);string before=Image(db);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();int index=Array.FindIndex(steps,step=>step.Version==failingVersion);
            var published=steps[index];using var cts=new CancellationTokenSource();
            steps[index]=published with {Apply=async(c,tx,t)=>
            {await published.Apply(c,tx,t);if(cancel){cts.Cancel();t.ThrowIfCancellationRequested();}throw new InvalidOperationException("after compatible schema rebuild");}};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        }
        foreach(int mode in new[]{2,4})
        foreach(string change in new[]{
            "ALTER TABLE local_account_premium ADD COLUMN unknown_fact TEXT;UPDATE local_account_premium SET unknown_fact='retain';",
            "ALTER TABLE local_weapon_assets ADD COLUMN unknown_fact TEXT;UPDATE local_weapon_assets SET unknown_fact='retain';",
            "CREATE UNIQUE INDEX crystal_unknown_unique ON local_account_premium(expires_at);",
            "DROP TRIGGER next_equipped_weapons_delete;CREATE TRIGGER next_equipped_weapons_delete INSTEAD OF DELETE ON local_equipped_weapons BEGIN SELECT 1; END;",
            "ALTER TABLE local_entry_accounts ADD COLUMN unique_avatar_gauge INTEGER NOT NULL DEFAULT 0 CHECK(unique_avatar_gauge BETWEEN 0 AND 1000);",
            "UPDATE next_schema_modules SET version=28 WHERE module='local-entry';",
            "UPDATE next_schema_modules SET version="+(mode==2?27:26)+" WHERE module='local-entry';",
            "UPDATE next_schema_modules SET version=25 WHERE module='local-entry';"})
        {
            using var file=new HistoricalSqliteFile();using var db=await MigrationStart(file,mode);Sql(db,change);string before=Image(db);
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.Foundation,default));
            Check.Equal(before,Image(db));
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(before,Image(db));
        }
        using(var file=new HistoricalSqliteFile())
        using(var db=await MigrationStart(file,2))
        {
            Sql(db,"CREATE TABLE crystal_weapon_owner(uid TEXT REFERENCES local_weapon_assets(instance_id));INSERT INTO crystal_weapon_owner VALUES('112233445566778899aabbccddeeff00');");
            string before=Image(db);
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(before,Image(db));
        }
    }
}
