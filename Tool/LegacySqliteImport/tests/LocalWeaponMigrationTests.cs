using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class LocalWeaponMigrationTests
{
    private const uint Template=0x11223344,Quality=0x01234567;
    private static readonly Guid Instance=Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon legacy schema upgrade retains character and transactional grant failure rolls back",Migration);
    }

    private static async Task Migration()
    {
        string database=ProtectedSqliteWorkspace.ReserveSpoolFile();
        const ushort id=200;
        try
        {
            HistoricalLocalDatabaseFixture.Populate(database,1);
            using(var connection=HistoricalLocalDatabaseFixture.Open(database))
            using(var command=connection.CreateCommand())
            {
                command.CommandText="UPDATE local_entry_characters SET level=1,revision=0;UPDATE local_entry_accounts SET owner=NULL,phase=5,selected_id=NULL;";
                command.ExecuteNonQuery();
            }
            var store=new SqliteStateStore(database);
            await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
            Check.Throws<SqliteException>(()=>Grant(database,id,0));
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
            {
                var character=login.Proposed.Characters.Single();
                Check.Equal((byte)1,character.Level);Check.True(character.Weapon is null);
            }
            Grant(database,id);
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
            {
                var character=login.Proposed.Characters.Single();
                Check.Equal((byte)3,character.Level);Check.Equal(Instance,character.Weapon!.InstanceId);
            }
        }
        finally{File.Delete(database);}
    }

    private static void Grant(string database,ushort id,uint quality=Quality)
    {
        using var db=HistoricalLocalDatabaseFixture.Open(database);
        using var transaction=db.BeginTransaction();
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="""
            UPDATE local_entry_characters SET level=3,town=38,area=2,revision=revision+1 WHERE id=$id;
            INSERT INTO local_equipped_weapons VALUES($id,$instance,$template,$quality,45,45,3,1,$hash);
            """;
        command.Parameters.AddWithValue("$id",id);command.Parameters.AddWithValue("$instance",Instance.ToString("N"));
        command.Parameters.AddWithValue("$template",(long)Template);command.Parameters.AddWithValue("$quality",(long)quality);
        command.Parameters.AddWithValue("$hash",new string('A',64));command.ExecuteNonQuery();transaction.Commit();
    }
}
