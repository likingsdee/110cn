using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static readonly byte[] CacheOriginal=Encoding.UTF8.GetBytes("""
          { "historic": {"Key":"historic", "Input":"input-A", "Result":"result-A", "Revision":9,
             "Future":{"Amount":0,"Amount":18446744073709551615,"Title":"保留原字节"}} }
        """+"\t\r\n");

    private static async Task CacheInsertCharacterAsync(MySqlConnectionFactory factory,int character,int slot,byte[] bytes,CancellationToken token)
    {
        await using var db=await factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(token);
        using var command=db.CreateCommand();command.Transaction=tx;
        command.CommandText="""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
                SELECT @id,account,@slot,CONCAT('Receipt',@id),CONCAT('receipt',@id),job,level,created,revision,stats_json,
                    resource_hash,town,area,x,y,direction,state,wire_tail FROM local_entry_characters WHERE id=1;
            INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(@id,@json);
            UPDATE local_character_id_sequence SET high_water=GREATEST(high_water,@id) WHERE account='local';
            """;
        command.Parameters.AddWithValue("@id",character);command.Parameters.AddWithValue("@slot",slot);
        command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=bytes;
        await command.ExecuteNonQueryAsync(token);await tx.CommitAsync(token);
    }
    private static async Task<(ImmutableDictionary<string,LocalRewardReceipt> Values,MySqlStateStore.ReceiptJson? Memo)> CacheReadAsync(
        MySqlConnectionFactory factory,MySqlStateStore store,int character,CancellationToken token,MySqlStateStore.ReceiptJson? expected=null)
    {
        await using var db=await factory.OpenAsync(token);await using var tx=await db.BeginTransactionAsync(token);
        return await store.ReadReceiptJsonAsync(db,tx,character,token,expected);
    }
    private static async Task<byte[]> CacheReadStoredAsync(MySqlConnectionFactory factory,int character,CancellationToken token)
    {
        if(character==Character)return await ReadStoredAsync(factory,token);
        await using var db=await factory.OpenAsync(token);using var command=db.CreateCommand();
        command.CommandText="SELECT receipts_json FROM local_character_receipts WHERE character_id=@id";
        command.Parameters.AddWithValue("@id",character);return (byte[])(await command.ExecuteScalarAsync(token))!;
    }
    private static async Task CacheScopeAndCoherence()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);var store=new MySqlStateStore(lease);
        await SetStoredAsync(fixture.Factory,CacheOriginal,token);
        await CacheInsertCharacterAsync(fixture.Factory,2,1,CacheOriginal,token);
        var first=await CacheReadAsync(fixture.Factory,store,Character,token);Check.True(first.Memo is not null);
        // Identical SQL bytes do not authorize borrowing a different character's prepared proof.
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {await CacheReadAsync(fixture.Factory,store,2,token,first.Memo);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            using var write=await BeginLockedWriteAsync(lease,token);
            using var second=write.Connection.CreateCommand();second.Transaction=write.Transaction;
            second.CommandText="SELECT id FROM local_entry_characters WHERE id=2 FOR UPDATE";
            Check.Equal(2L,Convert.ToInt64(await second.ExecuteScalarAsync(token)));
            await store.SaveReceiptJsonAsync(write.Connection,write.Transaction,2,first.Values.Add(NewReceipt.Key,NewReceipt),first.Memo,token);
        });
        Check.Bytes(CacheOriginal,await ReadStoredAsync(fixture.Factory,token));
        Check.Bytes(CacheOriginal,await CacheReadStoredAsync(fixture.Factory,2,token));

        byte[] other=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(CacheOriginal).Replace("input-A","input-B",StringComparison.Ordinal));
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var command=db.CreateCommand();command.CommandText="UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=2";
            command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=other;Check.Equal(1,await command.ExecuteNonQueryAsync(token));
        }
        var secondRead=await CacheReadAsync(fixture.Factory,store,2,token);
        Check.Equal("input-B",secondRead.Values["historic"].Input);
        var again=await CacheReadAsync(fixture.Factory,store,Character,token);
        Check.True(ReferenceEquals(first.Values,again.Values),"Reading another character evicted a live receipt memo");

        byte[] changed=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(CacheOriginal)
            .Replace("input-A","input-Z",StringComparison.Ordinal).Replace("result-A","result-Z",StringComparison.Ordinal));
        Check.Equal(CacheOriginal.Length,changed.Length);
        ImmutableDictionary<string,LocalRewardReceipt> historical;
        await using(var oldDb=await fixture.Factory.OpenAsync(token))
        await using(var oldTx=await oldDb.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token))
        {
            Check.Equal("input-A",(await store.ReadReceiptJsonAsync(oldDb,oldTx,Character,token)).Values["historic"].Input);
            await SetStoredAsync(fixture.Factory,changed,token);
            var edited=await CacheReadAsync(fixture.Factory,store,Character,token);
            Check.Equal("input-Z",edited.Values["historic"].Input);Check.Equal("result-Z",edited.Values["historic"].Result);
            Check.True(!ReferenceEquals(first.Values,edited.Values));
            // An old consistent read may repopulate the cache after a newer read.
            historical=(await store.ReadReceiptJsonAsync(oldDb,oldTx,Character,token)).Values;
            Check.Equal("input-A",historical["historic"].Input);Check.Equal("result-A",historical["historic"].Result);
        }
        var current=await CacheReadAsync(fixture.Factory,store,Character,token);
        Check.Equal("input-Z",current.Values["historic"].Input);Check.Equal("result-Z",current.Values["historic"].Result);
        Check.True(!ReferenceEquals(historical,current.Values));
        ImmutableDictionary<string,LocalRewardReceipt> staged;
        using(var abandoned=await BeginLockedWriteAsync(lease,token))
        {
            var before=await store.ReadReceiptJsonAsync(abandoned.Connection,abandoned.Transaction,Character,token);
            var expected=await store.SaveReceiptJsonAsync(abandoned.Connection,abandoned.Transaction,Character,
                before.Values.Add(NewReceipt.Key,NewReceipt),before.Memo,token);
            Check.True(expected is not null);
            staged=(await store.ReadReceiptJsonAsync(abandoned.Connection,abandoned.Transaction,Character,token,expected)).Values;
            Check.Equal(2,staged.Count);
            var interleaved=await store.ReadReceiptJsonAsync(abandoned.Connection,abandoned.Transaction,2,token);
            Check.True(ReferenceEquals(secondRead.Values,interleaved.Values));
            Check.True(ReferenceEquals(staged,(await store.ReadReceiptJsonAsync(abandoned.Connection,abandoned.Transaction,Character,token,expected)).Values));
        }
        Check.Bytes(changed,await ReadStoredAsync(fixture.Factory,token));
        var rolledBack=await CacheReadAsync(fixture.Factory,store,Character,token);
        Check.Equal(1,rolledBack.Values.Count);Check.True(!rolledBack.Values.ContainsKey(NewReceipt.Key));
        Check.Equal("input-Z",rolledBack.Values["historic"].Input);Check.Equal("result-Z",rolledBack.Values["historic"].Result);
        Check.True(!ReferenceEquals(staged,rolledBack.Values));
        var surviving=await CacheReadAsync(fixture.Factory,store,2,token);
        Check.True(ReferenceEquals(secondRead.Values,surviving.Values));
        Check.True(ReferenceEquals(rolledBack.Values,(await CacheReadAsync(fixture.Factory,store,Character,token)).Values));
        await AppendAsync(lease,store,NewReceipt,token);
        CheckOriginalBytes(changed,await ReadStoredAsync(fixture.Factory,token));
        Check.Bytes(other,await CacheReadStoredAsync(fixture.Factory,2,token));
        var cold=await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token);
        Check.Equal(2,cold.Count);Check.Equal("result-Z",cold["historic"].Result);
        Check.True(LocalItemRules.SameReceipt(NewReceipt,cold[NewReceipt.Key]));
    }
    private static MySqlStateStore.ReceiptJson CacheSmallMemo(long character,int retainedBytes)
    {
        byte[] backing=new byte[retainedBytes];backing[0]=(byte)'{';backing[1]=(byte)'}';
        ReadOnlyMemory<byte> visible=backing.AsMemory(0,2);
        // The visible JSON is two bytes; its slice keeps the entire backing allocation alive.
        return new(character,visible.Length,1,Convert.ToHexStringLower(SHA256.HashData(visible.Span)),
            ImmutableDictionary<string,LocalRewardReceipt>.Empty,[visible],backing.Length);
    }
    private static Task CacheBudgets()
    {
        var first=CacheSmallMemo(1,64);var second=CacheSmallMemo(2,48);var third=CacheSmallMemo(3,16);
        var entries=new MySqlStateStore.ReceiptJsonMemoCache(128,2);
        entries.Put(first);entries.Put(second);Check.Equal(2,entries.Count);Check.Equal(112,entries.RetainedBytes);
        Check.True(ReferenceEquals(first,entries.Get(1)));entries.Put(third);
        Check.Equal(2,entries.Count);Check.Equal(80,entries.RetainedBytes);Check.True(entries.Get(2) is null);
        Check.True(ReferenceEquals(first,entries.Get(1)));Check.True(ReferenceEquals(third,entries.Get(3)));

        var bytes=new MySqlStateStore.ReceiptJsonMemoCache(128,8);var largerThird=CacheSmallMemo(3,48);
        bytes.Put(first);bytes.Put(second);Check.True(ReferenceEquals(first,bytes.Get(1)));bytes.Put(largerThird);
        Check.Equal(2,bytes.Count);Check.Equal(112,bytes.RetainedBytes);Check.True(bytes.Get(2) is null);
        Check.True(ReferenceEquals(first,bytes.Get(1)));Check.True(ReferenceEquals(largerThird,bytes.Get(3)));
        var replacement=CacheSmallMemo(1,16);bytes.Put(replacement);
        Check.Equal(2,bytes.Count);Check.Equal(64,bytes.RetainedBytes);
        Check.True(ReferenceEquals(replacement,bytes.Get(1)));
        var oversized=replacement with {Segments=[],RetainedBytes=0};
        bytes.Put(oversized);
        Check.Equal(1,bytes.Count);Check.Equal(48,bytes.RetainedBytes);Check.True(ReferenceEquals(oversized,bytes.Get(1)));
        // Different characters may map to the same weak slot. Never return another history.
        var collision=oversized with {CharacterId=9};
        bytes.Put(collision);
        Check.True(bytes.Get(1) is null);Check.True(ReferenceEquals(collision,bytes.Get(9)));
        Check.True(ReferenceEquals(largerThird,bytes.Get(3)));
        bytes.Put(first);bytes.Put(CacheSmallMemo(1,129));
        Check.Equal(1,bytes.Count);Check.Equal(48,bytes.RetainedBytes);Check.True(bytes.Get(1) is null);
        Check.True(ReferenceEquals(largerThird,bytes.Get(3)));
        bytes.Put(CacheSmallMemo(4,129));
        Check.Equal(1,bytes.Count);Check.Equal(48,bytes.RetainedBytes);Check.True(bytes.Get(4) is null);
        Check.True(ReferenceEquals(largerThird,bytes.Get(3)));
        return Task.CompletedTask;
    }
}
