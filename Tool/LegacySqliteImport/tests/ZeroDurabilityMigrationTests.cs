using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ZeroDurabilityMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Weapon schema26 preserves complete old rows objects and rolls back failure cancellation and external FK",Upgrade);}
    private static void Sql(SqliteConnection db,string text,SqliteTransaction? tx=null)
    {using var c=db.CreateCommand();c.Transaction=tx;c.CommandText=text;c.ExecuteNonQuery();}
    private static async Task<SqliteConnection> V25(HistoricalSqliteFile file)
    {
        await ItemQuickSlotMigrationTests.V24(file);
        var db=file.Open();
        try
        {
            using var tx=db.BeginTransaction();await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[24].Apply(db,tx,default);
            Sql(db,"UPDATE next_schema_modules SET version=25 WHERE module='local-entry'",tx);tx.Commit();return db;
        }
        catch { db.Dispose(); throw; }
    }
    private static async Task Upgrade()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();using var db=await V25(file);string before=ItemQuickSlotMigrationTests.Image(db);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[25];using var cts=new CancellationTokenSource();
            steps[25]=published with {Apply=async(c,tx,t)=>
            {await published.Apply(c,tx,t);if(cancel){cts.Cancel();t.ThrowIfCancellationRequested();}throw new InvalidOperationException("after weapon rebuild");}};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            using var read=db.CreateCommand();read.CommandText="SELECT rowid||':'||hex(raw119)||':'||hex(detail)||':'||attributes_json FROM local_weapon_assets WHERE rowid=73";
            string row=(string)read.ExecuteScalar()!;Check.True(before.Contains("112233445566778899aabbccddeeff00",StringComparison.Ordinal));
            Sql(db,"UPDATE local_weapon_assets SET maximum_durability=0,durability=0 WHERE rowid=73");
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_weapon_assets SET durability=1 WHERE rowid=73"));
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_weapon_assets SET maximum_durability=-1 WHERE rowid=73"));
            Check.True(row.Contains("保留",StringComparison.Ordinal));
            string stable=ItemQuickSlotMigrationTests.Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            Check.Equal(stable,ItemQuickSlotMigrationTests.Image(db));
        }
        using(var file=new HistoricalSqliteFile())
        using(var db=await V25(file))
        {
            Sql(db,"CREATE TABLE zero_durability_external(uid TEXT REFERENCES local_weapon_assets(instance_id));INSERT INTO zero_durability_external VALUES('112233445566778899aabbccddeeff00');");
            string before=ItemQuickSlotMigrationTests.Image(db);
            await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));
        }
    }
}
