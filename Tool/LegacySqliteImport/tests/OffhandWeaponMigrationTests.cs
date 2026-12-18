using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class OffhandWeaponMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Offhand schema30 rows views rollback cancellation and external FK preservation",Migration);}

    private static async Task<SqliteConnection> V29(HistoricalSqliteFile file)
    {
        await ItemQuickSlotMigrationTests.V24(file);
        var db=file.Open();
        try
        {
            using var tx=db.BeginTransaction();
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Skip(24).Take(5))await step.Apply(db,tx,default);
            using var command=db.CreateCommand();command.Transaction=tx;command.CommandText="UPDATE next_schema_modules SET version=29 WHERE module='local-entry'";command.ExecuteNonQuery();
            tx.Commit();return db;
        }
        catch { db.Dispose(); throw; }
    }
    private static async Task Migration()
    {
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();using var db=await V29(file);string before=ItemQuickSlotMigrationTests.Image(db);var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            var migration=steps[29];using var cts=new CancellationTokenSource();steps[29]=migration with {Apply=async(c,tx,t)=>
                {await migration.Apply(c,tx,t);if(cancel){cts.Cancel();t.ThrowIfCancellationRequested();}throw new InvalidOperationException("after offhand rebuild");}};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            using var command=db.CreateCommand();command.CommandText="UPDATE local_weapon_assets SET location=3,slot=24 WHERE rowid=73";command.ExecuteNonQuery();
            command.CommandText="SELECT count(*) FROM local_equipped_weapons WHERE instance_id=(SELECT instance_id FROM local_weapon_assets WHERE rowid=73)";Check.Equal(0L,(long)command.ExecuteScalar()!);
            // The historical fixture already has another main weapon. Slot24
            // must not overwrite it or become visible through the legacy view.
            command.CommandText="UPDATE local_weapon_assets SET slot=12 WHERE rowid=73";Check.Throws<SqliteException>(()=>command.ExecuteNonQuery());
            command.CommandText="SELECT count(*) FROM local_equipped_weapons WHERE instance_id=(SELECT instance_id FROM local_weapon_assets WHERE rowid=73)";Check.Equal(0L,(long)command.ExecuteScalar()!);
            command.CommandText="UPDATE local_weapon_assets SET slot=26 WHERE rowid=73";Check.Throws<SqliteException>(()=>command.ExecuteNonQuery());
            string stable=ItemQuickSlotMigrationTests.Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,ItemQuickSlotMigrationTests.Image(db));
        }
        using(var file=new HistoricalSqliteFile())
        using(var db=await V29(file))
        {
            using var command=db.CreateCommand();command.CommandText="CREATE TABLE offhand_external(uid TEXT REFERENCES local_weapon_assets(instance_id));INSERT INTO offhand_external VALUES('112233445566778899aabbccddeeff00')";command.ExecuteNonQuery();
            string before=ItemQuickSlotMigrationTests.Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));Check.Equal(before,ItemQuickSlotMigrationTests.Image(db));
        }
    }
}
