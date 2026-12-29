using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task WeeklyLoginHistory()
    {
        var token=CancellationToken.None;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease,fastRuntimePath:true);
        await CacheInsertCharacterAsync(fixture.Factory,2,1,CacheOriginal,token);
        await using var db=await fixture.Factory.OpenAsync(token);
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json)
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<800)
            SELECT 1,i,JSON_OBJECT(CONCAT('dungeon-death:',i),JSON_OBJECT('Key',CONCAT('dungeon-death:',i),
                'Input',REPEAT('abcdef',1100),'Result',CONCAT('kill',i),'Revision',i)) FROM n;
            """;
        await cmd.ExecuteNonQueryAsync(token);
        var a=new LocalCharacter(1,0,"Receipt",0,110,1,9,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,"");
        var b=a with {Id=2,Name="Receipt2"};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.CharacterList,[a,b],null);
        var cold=await store.ReadWeeklyReceiptsAsync(account,[a,b],token);
        Check.False(cold.ContainsKey(1));
        Check.Equal(1,cold[2].Count);
        Check.Equal(0,(await store.ReadWeeklyReceiptsAsync(account with {Account="other"},[a,b],token)).Count);
        async Task<MySqlStateStore.ReceiptJson> Login(MySqlStateStore target)
        {
            await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,true,token);
            var result=await target.ReadReceiptJsonAsync(db,tx,1,token,loginRead:true);
            await tx.CommitAsync(token);
            return result.Memo!;
        }
        var full=await Login(new MySqlStateStore(lease));
        var memo=await Login(store);
        Check.Equal(full.Digest,memo.Digest);
        Check.Equal(full.Length,memo.Length);
        Check.Equal(full.ChunkCount,memo.ChunkCount);
        Check.True(full.TailGeneration.SequenceEqual(memo.TailGeneration));
        Check.True(memo.RetainedBytes>0 && memo.RetainedBytes<full.RetainedBytes);
        var loaded=memo.Values;
        Check.Equal(800,loaded.Count);
        Check.Equal("kill800",loaded["dungeon-death:800"].Result);
        var hot=await store.ReadWeeklyReceiptsAsync(account,[a],token);
        Check.True(ReferenceEquals(loaded,hot[1]));
        Check.True(ReferenceEquals(loaded,await ColdReadAsync(fixture.Factory,store,token)));
        await AppendAsync(lease,store,new("tail","input","done",801),token);
        Check.False((await store.ReadWeeklyReceiptsAsync(account,[a],token)).ContainsKey(1));
        var more=await ColdReadAsync(fixture.Factory,store,token);
        Check.Equal(801,more.Count);
        Check.True(ReferenceEquals(loaded["dungeon-death:800"],more["dungeon-death:800"]));
        cmd.CommandText="""
            UPDATE local_character_receipt_appends SET receipts_json=REPLACE(receipts_json,'kill800','edit800')
            WHERE character_id=1 AND append_no=800;
            """;
        // Pin an old read view. Auxiliary connections opened after the edit must
        // fall back to this view, never mix the changed row into the original seal.
        await using (var prior=await fixture.Factory.OpenAsync(token))
        await using (var pinned=await prior.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,true,token))
        {
            using var seal=prior.CreateCommand();
            seal.Transaction=pinned;
            seal.CommandText="SELECT receipt_generation FROM local_character_receipt_generations WHERE character_id=1";
            await seal.ExecuteScalarAsync(token);
            await cmd.ExecuteNonQueryAsync(token);
            var isolated=new MySqlStateStore(lease,fastRuntimePath:true);
            var old=await isolated.ReadReceiptJsonAsync(prior,pinned,1,token,loginRead:true);
            Check.Equal("kill800",old.Values["dungeon-death:800"].Result);
            Check.Equal(801,old.Values.Count);
            await pinned.CommitAsync(token);
        }
        Check.False((await store.ReadWeeklyReceiptsAsync(account,[a],token)).ContainsKey(1));
        var changed=(await Login(store)).Values;
        Check.Equal("edit800",changed["dungeon-death:800"].Result);
        cmd.CommandText="""
            UPDATE local_character_receipt_appends SET receipts_json=(
              SELECT json_copy FROM (SELECT receipts_json AS json_copy FROM local_character_receipt_appends
                WHERE character_id=1 AND append_no=799 LIMIT 1) t)
            WHERE character_id=1 AND append_no=800;
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(async ()=>await Login(store));
    }
}
