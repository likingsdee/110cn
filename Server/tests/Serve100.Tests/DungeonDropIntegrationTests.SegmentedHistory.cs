using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task<byte[][]> SeedSegmentedPickupHistory(Fixture f,ushort id,
        Dictionary<string,LocalRewardReceipt> history,int appendCount)
    {
        Check.True(appendCount>0&&appendCount<=history.Count);
        var ordered=history.OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToArray();
        var documents=new byte[appendCount][];
        for(int index=0;index<appendCount;index++)
        {
            int start=index*ordered.Length/appendCount,end=(index+1)*ordered.Length/appendCount;
            var values=new Dictionary<string,LocalRewardReceipt>(StringComparer.Ordinal);
            for(int receipt=start;receipt<end;receipt++)values.Add(ordered[receipt].Key,ordered[receipt].Value);
            Check.True(values.Count>0);documents[index]=JsonSerializer.SerializeToUtf8Bytes(values);
        }
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
        await using(var transaction=await db.BeginTransactionAsync(f.Token))
        using(var insert=db.CreateCommand())
        {
            insert.Transaction=transaction;insert.Parameters.AddWithValue("@id",id);
            insert.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=@id";
            await insert.ExecuteNonQueryAsync(f.Token);
            insert.CommandText="UPDATE local_character_receipts SET receipts_json=X'7B7D' WHERE character_id=@id";
            Check.Equal(1,await insert.ExecuteNonQueryAsync(f.Token));
            // Only source JSON is written. The real schema computes both STORED
            // metadata columns, just as it does for production receipt appends.
            insert.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(@id,@number,@json)";
            var number=insert.Parameters.Add("@number",MySqlDbType.Int32);
            var json=insert.Parameters.Add("@json",MySqlDbType.LongBlob);
            for(int index=0;index<documents.Length;index++)
            {
                number.Value=index+1;json.Value=documents[index];
                Check.Equal(1,await insert.ExecuteNonQueryAsync(f.Token));
            }
            await transaction.CommitAsync(f.Token);
        }
        await AssertSegmentedPickupHistory(f,id,documents,0);
        return documents;
    }

    private static async Task AssertSegmentedPickupHistory(Fixture f,ushort id,byte[][] original,int additions)
    {
        await using var db=await f.Database.Factory.OpenAsync(f.Token,dedicated:true);
        using var query=db.CreateCommand();query.Parameters.AddWithValue("@id",id);
        query.CommandText="""
            SELECT receipts_json,receipts_length,receipts_sha256 FROM local_character_receipts WHERE character_id=@id;
            SELECT receipts_json,receipts_length,receipts_sha256,append_no FROM local_character_receipt_appends
                WHERE character_id=@id ORDER BY append_no
            """;
        await using var rows=await query.ExecuteReaderAsync(f.Token);
        Check.True(await rows.ReadAsync(f.Token));Check.Bytes("{}"u8.ToArray(),CheckDocument());
        Check.True(await rows.NextResultAsync(f.Token));int count=0;
        while(await rows.ReadAsync(f.Token))
        {
            Check.Equal(++count,rows.GetInt32(3));byte[] actual=CheckDocument();
            if(count<=original.Length)Check.Bytes(original[count-1],actual);
        }
        Check.Equal(original.Length+additions,count);

        byte[] CheckDocument()
        {
            byte[] actual=rows.GetFieldValue<byte[]>(0);
            Check.Equal(actual.LongLength,rows.GetInt64(1));
            Check.Bytes(SHA256.HashData(actual),rows.GetFieldValue<byte[]>(2));
            return actual;
        }
    }
}
