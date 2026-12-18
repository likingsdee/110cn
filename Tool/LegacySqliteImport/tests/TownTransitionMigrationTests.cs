using System.Text.Json;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class TownTransitionMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town transition existing Next schema preserves characters and rejects partial saved return points",SchemaUpgrade);
    }

    private static async Task SchemaUpgrade()
    {
        string database=ProtectedSqliteWorkspace.ReserveSpoolFile();
        try
        {
            // Frozen historical DDL independently describes the old character and account.
            HistoricalLocalDatabaseFixture.Populate(database,1);
            Sql(database,"UPDATE local_entry_accounts SET owner=NULL,phase=5,selected_id=NULL;");
            string before=CharacterRows(database,appendAbsentReturnPoint:true);
            Check.Equal(0L,Scalar(database,"SELECT count(*) FROM pragma_table_info('local_entry_characters') WHERE name LIKE 'return_%'"));
            var store=new SqliteStateStore(database);
            await store.InitializeLocalEntryAsync(default);
            Check.Equal(5L,Scalar(database,"SELECT count(*) FROM pragma_table_info('local_entry_characters') WHERE name LIKE 'return_%'"));
            Check.Equal(before,CharacterRows(database));
            await store.InitializeLocalEntryAsync(default);
            Check.Equal(before,CharacterRows(database));
            Sql(database,"UPDATE local_entry_characters SET return_town=38");
            string partial=CharacterRows(database);
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await store.PrepareLoginAsync(Guid.NewGuid(),default);});
            Check.Equal(partial,CharacterRows(database));
            Check.Equal(1L,Scalar(database,"SELECT count(*) FROM local_entry_accounts WHERE owner IS NULL"));
            using var released=File.Open(database,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            Check.True(released.Length>0);
        }
        finally{File.Delete(database);}
    }

    private static void Sql(string path,string text)
    {
        using var db=HistoricalLocalDatabaseFixture.Open(path);
        using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
    }

    private static long Scalar(string path,string text)
    {
        using var db=HistoricalLocalDatabaseFixture.Open(path);
        using var command=db.CreateCommand();command.CommandText=text;return (long)command.ExecuteScalar()!;
    }

    private static string CharacterRows(string path,bool appendAbsentReturnPoint=false)
    {
        using var db=HistoricalLocalDatabaseFixture.Open(path);
        using var command=db.CreateCommand();
        command.CommandText="SELECT id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail"
            +(appendAbsentReturnPoint?"":",return_town,return_area,return_x,return_y,return_direction")+" FROM local_entry_characters ORDER BY id";
        using var reader=command.ExecuteReader();var rows=new List<object?[]>();
        while(reader.Read())
        {
            IEnumerable<object?> row=Enumerable.Range(0,reader.FieldCount).Select(at=>reader.IsDBNull(at)?null:reader.GetValue(at));
            if(appendAbsentReturnPoint)row=row.Concat(Enumerable.Repeat<object?>(null,5));
            rows.Add(row.ToArray());
        }
        return JsonSerializer.Serialize(rows);
    }
}
