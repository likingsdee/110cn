using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task OfflineArchiveLoginPriority()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease);
        await using var db=await fixture.Factory.OpenAsync(token);
        using var query=db.CreateCommand();
        query.CommandText="""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail)
            SELECT 2,account,1,'Small','small',job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail
            FROM local_entry_characters WHERE id=1;
            INSERT INTO local_character_receipts(character_id) VALUES(2);
            INSERT INTO local_character_receipt_archives(character_id,archive_no,created_at,block_count,payload_sha256,payload_gzip)
            VALUES(2,1,UNIX_TIMESTAMP()-31*86400,1,UNHEX(SHA2('expired',256)),'expired');
            INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json)
            WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<14519),
            receipts AS (SELECT n,CASE n WHEN 14518 THEN @questKey WHEN 14519 THEN 'dungeon-pickup:0123456789abcdef0123456789abcdef:1:0:0:402' ELSE CONCAT('keep:',n) END AS k FROM numbers)
            SELECT /*+ SET_VAR(cte_max_recursion_depth=15000) */ 1,n,JSON_OBJECT(k,JSON_OBJECT('Key',k,'Input','in','Result','ok','Revision',1))
            FROM receipts
            """;
        const string questKey="dungeon-pickup:0123456789abcdef0123456789abcdef:1:0:0:401";
        query.Parameters.AddWithValue("@questKey",questKey);
        await query.ExecuteNonQueryAsync(token);
        var profile=LocalGameplayProfile.Empty;
        var quest=new LocalActiveQuest(new string('A',64),[1],ImmutableHashSet.Create(questKey));
        profile=profile with {Quests=profile.Quests with {Active=profile.Quests.Active.Add(123,quest)}};
        query.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=1";
        query.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(profile));
        await query.ExecuteNonQueryAsync(token);
        var first=(await store.ReadOfflineReceiptCandidatesAsync(0,1,token)).Single();
        var second=(await store.ReadOfflineReceiptCandidatesAsync(first.CharacterId,1,token)).Single();
        Check.Equal(1L,first.CharacterId);
        Check.Equal(2L,second.CharacterId);
        Check.True(second.ExpiryDue);
        Check.Equal(0,(await store.ReadOfflineReceiptCandidatesAsync(second.CharacterId,1,token)).Count);
        query.CommandText="UPDATE local_entry_characters SET revision=revision+1 WHERE id=1";
        await query.ExecuteNonQueryAsync(token);
        Check.True(await store.TryArchiveOfflineReceiptsAsync(first,token) is null);

        // Wait until the worker owns the account and is blocked on this particular archive row.
        // Login must take priority while that row stays locked.
        var owner=Guid.NewGuid();
        await using(var blocking=await db.BeginTransactionAsync(token))
        {
            query.Transaction=blocking;
            query.CommandText="SELECT archive_no FROM local_character_receipt_archives WHERE character_id=2 AND archive_no=1 FOR UPDATE";
            await query.ExecuteScalarAsync(token);
            var archive=store.TryArchiveOfflineReceiptsAsync(second,token);
            await WaitForArchiveDeleteAsync(fixture.Factory,archive,token);
            var time=Stopwatch.StartNew();
            using(var login=await store.PrepareLoginAsync(owner,token).AsTask().WaitAsync(TimeSpan.FromSeconds(10),token))
                login.Commit();
            Console.WriteLine($"Login with 14,519 historical blocks while archival was blocked: {time.ElapsedMilliseconds} ms");
            try { Check.True(await archive.WaitAsync(TimeSpan.FromSeconds(10),token) is null); }
            catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
            await blocking.RollbackAsync(token);
        }
        query.Transaction=null;
        query.CommandText="SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=1";
        Check.Equal(14519L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        query.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=2";
        Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        await store.ReleaseOwnerAsync(owner,token);

        // Commit one character, then resume from disk with a new store instance.
        first=(await store.ReadOfflineReceiptCandidatesAsync(0,1,token)).Single();
        Check.True(await store.TryArchiveOfflineReceiptsAsync(first,token) is not null);
        var restarted=new MySqlStateStore(lease);
        second=(await restarted.ReadOfflineReceiptCandidatesAsync(first.CharacterId,1,token)).Single();
        Check.True(await restarted.TryArchiveOfflineReceiptsAsync(second,token) is not null);
        query.CommandText="SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=1";
        Check.Equal(14518L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        query.CommandText="SELECT receipts_json FROM local_character_receipt_appends WHERE character_id=1 AND append_no=14518";
        using(var retained=JsonDocument.Parse((byte[])(await query.ExecuteScalarAsync(token))!))
            Check.True(retained.RootElement.TryGetProperty(questKey,out _));
        query.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1";
        Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        query.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=2";
        Check.Equal(0L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
    }

    private static async Task WaitForArchiveDeleteAsync(MySqlConnectionFactory factory,Task archive,CancellationToken token)
    {
        await using var observer=await factory.OpenAsync(token);
        using var command=observer.CreateCommand();
        command.CommandText="""
            SELECT EXISTS(SELECT 1 FROM information_schema.PROCESSLIST WHERE DB=DATABASE()
                AND ID<>CONNECTION_ID() AND INFO LIKE 'DELETE FROM local_character_receipt_archives%')
            """;
        while(!archive.IsCompleted)
        {
            if(Convert.ToInt32(await command.ExecuteScalarAsync(token))==1)return;
            await Task.Delay(20,token);
        }
        await archive;
        throw new InvalidOperationException("Offline archival ended before account admission contention was observed.");
    }
}
