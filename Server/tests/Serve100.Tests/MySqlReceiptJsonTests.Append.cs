using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
namespace Serve100.Tests;
internal static partial class MySqlReceiptJsonTests
{
    private static async Task AppendKeepsBase()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease);
        await SetStoredAsync(fixture.Factory,CacheOriginal,token);
        await AppendAsync(lease,store,NewReceipt,token);
        await using var db=await fixture.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        sql.CommandText="SELECT receipts_json FROM local_character_receipts WHERE character_id=1";
        Check.Bytes(CacheOriginal,(byte[])(await sql.ExecuteScalarAsync(token))!);
        var cold=await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token);
        Check.Equal(2,cold.Count);Check.Equal(NewReceipt.Result,cold[NewReceipt.Key].Result);
    }

    private static async Task AppendCorruption()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);var store=new MySqlStateStore(lease);
        await SetStoredAsync(fixture.Factory,CacheOriginal,token);
        await AppendAsync(lease,store,NewReceipt,token);
        var before=await CacheReadAsync(fixture.Factory,store,Character,token);
        await using var db=await fixture.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        sql.CommandText="UPDATE local_character_receipt_appends SET append_no=2 WHERE character_id=1";
        Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        await Check.ThrowsAsync<InvalidDataException>(()=>ColdReadAsync(fixture.Factory,store,token));
        sql.CommandText="UPDATE local_character_receipt_appends SET append_no=1,receipts_json=@json WHERE character_id=1";
        var raw=sql.Parameters.Add("@json",MySqlDbType.LongBlob);raw.Value=CacheOriginal;
        await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(()=>ColdReadAsync(fixture.Factory,store,token));
        raw.Value=Encoding.UTF8.GetBytes("{}");await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(()=>ColdReadAsync(fixture.Factory,store,token));
        raw.Value=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new System.Collections.Generic.Dictionary<string,LocalRewardReceipt>
            {[NewReceipt.Key]=NewReceipt with {Result="new resulX"}});
        await sql.ExecuteNonQueryAsync(token);
        Check.Equal("new resulX",(await ColdReadAsync(fixture.Factory,store,token))[NewReceipt.Key].Result);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {
            using var write=await BeginLockedWriteAsync(lease,token);
            var next=new LocalRewardReceipt("next","i","r",11);
            await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,Character,before.Values.Add(next.Key,next),before.Memo,token);
        });
    }

    private static async Task AppendUpgrade()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using(var lease=await ActivateAsync(fixture.Factory,token)) { }
        await SetStoredAsync(fixture.Factory,CacheOriginal,token);
        await using var db=await fixture.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        var initial=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        // Exercise both old layout and CREATE-committed / marker-not-yet-written.
        for(int interrupted=0;interrupted<2;interrupted++)
        {
            sql.CommandText="ALTER TABLE local_character_receipts DROP CHECK local_character_receipts_chk_2, DROP CHECK local_character_receipts_chk_3, DROP COLUMN append_format, DROP COLUMN generation_format, DROP COLUMN receipts_sha256, DROP COLUMN receipts_length";
            await sql.ExecuteNonQueryAsync(token);
            if(interrupted==0){sql.CommandText="DROP TABLE local_character_receipt_appends";await sql.ExecuteNonQueryAsync(token);}
            else
            {
                sql.CommandText="DROP TRIGGER next_receipt_append_identity; ALTER TABLE local_character_receipt_appends DROP COLUMN receipts_sha256, DROP COLUMN receipts_length, DROP COLUMN insert_generation";
                await sql.ExecuteNonQueryAsync(token);
            }
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId);
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId);
            Check.Bytes(CacheOriginal,await ReadStoredAsync(fixture.Factory,token));
        }
        sql.CommandText="DROP TABLE local_character_receipt_appends";await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId));
        Check.True(!(await MySqlSchemaValidator.ReadTablesAsync(db,token)).ContainsKey("local_character_receipt_appends"));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{await using var rejected=await MySqlWriteLease.AcquireAsync(fixture.Factory,initial.DatabaseId,token);});
    }
}
