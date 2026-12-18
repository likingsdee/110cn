using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task BoundedLockProof()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);var store=new MySqlStateStore(lease);
        byte[] original=Encoding.UTF8.GetBytes("{\"large\":{\"Key\":\"large\",\"Input\":\"i\",\"Result\":\"r\",\"Future\":\""+new string('X',1024*1024)+"\"}}");
        await SetStoredAsync(fixture.Factory,original,token);
        await AppendAsync(lease,store,NewReceipt,token);
        await AppendAsync(lease,store,new("second","i","r",11),token);
        var prior=await CacheReadAsync(fixture.Factory,store,Character,token);
        using(var write=await BeginLockedWriteAsync(lease,token))
        {
            async Task<long> BytesSent()
            {
                using var command=write.Connection.CreateCommand();command.Transaction=write.Transaction;
                command.CommandText="SHOW SESSION STATUS LIKE 'Bytes_sent'";
                await using var rows=await command.ExecuteReaderAsync(token);Check.True(await rows.ReadAsync(token));
                return long.Parse(rows.GetString(1),System.Globalization.CultureInfo.InvariantCulture);
            }
            long before=await BytesSent();
            var current=await store.ReadReceiptJsonAsync(write.Connection,write.Transaction,Character,token,fingerprintCache:true);
            var added=new LocalRewardReceipt("third","i","r",12);
            var expected=await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,Character,current.Values.Add(added.Key,added),current.Memo,token);
            long transferred=await BytesSent()-before;
            Console.WriteLine($"RECEIPT_LOCK historyBytes={original.Length} transferredBytes={transferred}");
            Check.True(transferred<64*1024,"Appending one receipt transferred the full historical blob again");
            Check.Equal(4,(await store.ReadReceiptJsonAsync(write.Connection,write.Transaction,Character,token,expected)).Values.Count);
            transferred=await BytesSent()-before;
            Check.True(transferred<64*1024,"Final append verification transferred the full historical blob again");
            Check.Equal(4,(await store.ReadReceiptJsonAsync(write.Connection,write.Transaction,Character,token)).Values.Count);
            Check.True(await BytesSent()-before<64*1024,"A warm receipt read transferred the full historical blob again");
            // Even an unknown, same-length historical field must be checked
            // again after the append. A prior proof or parsed value is insufficient.
            using(var mutation=write.Connection.CreateCommand())
            {
                mutation.Transaction=write.Transaction;
                mutation.CommandText="UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=1";
                var bytes=mutation.Parameters.Add("@json",MySqlDbType.LongBlob);
                bytes.Value=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Replace('X','Y'));
                Check.Equal(1,await mutation.ExecuteNonQueryAsync(token));
                await Check.ThrowsAsync<InvalidDataException>(async()=>
                {await store.ReadReceiptJsonAsync(write.Connection,write.Transaction,Character,token,expected);});
                bytes.Value=original;Check.Equal(1,await mutation.ExecuteNonQueryAsync(token));
            }
            write.Commit();
        }
        // This prior proof lacks the newly committed third block.
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var write=await BeginLockedWriteAsync(lease,token);await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,Character,prior.Values.Add("stale",new("stale","i","r",13)),prior.Memo,token);});
        prior=await CacheReadAsync(fixture.Factory,store,Character,token);
        await using var db=await fixture.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        sql.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=1 AND append_no=3";await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var write=await BeginLockedWriteAsync(lease,token);await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,Character,prior.Values.Add("missing",new("missing","i","r",13)),prior.Memo,token);});
        prior=await CacheReadAsync(fixture.Factory,store,Character,token);
        sql.CommandText="UPDATE local_character_receipts SET receipts_json=@changed WHERE character_id=1";
        sql.Parameters.AddWithValue("@changed",Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Replace('X','Y')));await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var write=await BeginLockedWriteAsync(lease,token);await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,Character,prior.Values.Add("changed",new("changed","i","r",13)),prior.Memo,token);});
    }
}
