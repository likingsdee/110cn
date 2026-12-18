using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task ArcherSchemaMigration()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        Guid databaseId;
        LocalCharacter oldCharacter;
        await using(var lease=await Activate(fixture))
        {
            var store=new MySqlStateStore(lease);
            var list=await Roster(store,Guid.NewGuid());
            list=Commit(await store.PrepareCreateAsync(list,"原有角色",Template,100,default));
            oldCharacter=list.Characters.Single();
            // Fresh schema permits Archer; abandoning the prepared write rolls back ID and row.
            using(var abandoned=await store.PrepareCreateAsync(list,"未提交弓手",Template with {Job=16},101,default))
                Check.Equal((byte)16,abandoned.Proposed.Characters.Last().Job);
            Check.Equal(1,(await store.ReadLocalEntryAsync(list.OwnerGuid,list.Epoch,default)).Characters.Length);
            await store.ReleaseOwnerAsync(list.OwnerGuid,default);
        }
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!.DatabaseId;
            using var sql=db.CreateCommand();
            sql.CommandText="""
                ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4,
                    ADD CONSTRAINT local_entry_characters_chk_4 CHECK ((`job` between 0 and 15));
                UPDATE s9a1_storage_state SET format_version=12 WHERE singleton=1
                """;
            await sql.ExecuteNonQueryAsync();
            sql.CommandText="UPDATE local_entry_characters SET job=16 WHERE id=@id";
            sql.Parameters.AddWithValue("@id",oldCharacter.Id);
            try{await sql.ExecuteNonQueryAsync();throw new Exception("Old CHECK unexpectedly accepted Archer");}
            catch(MySqlException error){Check.Equal(3819,error.Number);}
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId));
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true);
        // The completed upgrade is restartable and does not rewrite old gameplay.
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true);
        await using(var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,databaseId,default))
        {
            var store=new MySqlStateStore(lease);var list=await Roster(store,Guid.NewGuid());
            Check.Equal(System.Text.Json.JsonSerializer.Serialize(oldCharacter),System.Text.Json.JsonSerializer.Serialize(list.Characters.Single()));
            list=Commit(await store.PrepareCreateAsync(list,"新建弓手",Template with {Job=16},102,default));
            var cold=await store.ReadLocalEntryAsync(list.OwnerGuid,list.Epoch,default);
            Check.Equal((byte)16,cold.Characters.Single(c=>c.Name=="新建弓手").Job);
            Check.Equal(oldCharacter.Id+1,cold.Characters.Single(c=>c.Job==16).Id);
            await Check.ThrowsAsync<ArgumentException>(async()=>
                await store.PrepareCreateAsync(list,"非法职业",Template with {Job=17},103,default));
            await store.ReleaseOwnerAsync(list.OwnerGuid,default);
        }
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            using var sql=db.CreateCommand();sql.CommandText="UPDATE local_entry_characters SET job=17";
            try{await sql.ExecuteNonQueryAsync();throw new Exception("New CHECK unexpectedly accepted job 17");}
            catch(MySqlException error){Check.Equal(3819,error.Number);}
            // A wider, unpublished constraint is drift, not an accepted predecessor.
            sql.CommandText="""
                ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4,
                    ADD CONSTRAINT local_entry_characters_chk_4 CHECK ((`job` between 0 and 17))
                """;
            await sql.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true));
    }
}
