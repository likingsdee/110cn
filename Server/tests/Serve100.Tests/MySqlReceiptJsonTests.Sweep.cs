using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task LargeReceiptSweep()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease,fastRuntimePath:true);
        await using var db=await fixture.Factory.OpenAsync(token);
        using var sql=db.CreateCommand();
        const string run="0123456789abcdef0123456789abcdef";
        string Pickup(int i)=>$"dungeon-pickup:{run}:1:0:0:{i}";
        string Death(int i)=>$"dungeon-death:{run}:1:0:0:{i}";
        var stoneKey=$"dungeon-passive-death:{run}:1:0:0:10673";
        var stone=new LocalRewardReceipt(stoneKey,
            JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptInput(LocalDungeonCombatRules.Source,
                LocalDungeonCombatRules.GrandineGroundVersion,"local",Guid.NewGuid(),1,1,Guid.Parse(run),104,
                1,0,0,100,0,10673,new string('A',64),1,39,Convert.ToBase64String(new byte[74]))),
            JsonSerializer.Serialize(new LocalDungeonPassiveDeathReceiptResult(10673,0,false)
                { DropRuleHash=new string('B',64) }),9);
        var single=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(stoneKey,stone);
        Check.True(MySqlStateStore.SelectRetiredReceiptKeys(single,[],token).Contains(stoneKey));
        Check.Equal(0,MySqlStateStore.SelectRetiredReceiptKeys(single,[stoneKey],token).Count);
        foreach(var guarded in new[]{stone with {Result=stone.Result.Replace("false","true")},
            stone with {Result=stone.Result[..^1]+",\"Future\":true}"},
            stone with {Input=stone.Input.Replace(LocalDungeonCombatRules.GrandineGroundVersion,"unknown")}})
            Check.Equal(0,MySqlStateStore.SelectRetiredReceiptKeys(single.SetItem(stoneKey,guarded),[],token).Count);

        var structured=new LocalRewardReceipt(Pickup(100),
            JsonSerializer.Serialize(new {Version=LocalDungeonDropRules.PickupVersion, RunId=Guid.Parse(run)}),"ok",9);
        var known=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(structured.Key,structured);
        Check.True(MySqlStateStore.SelectRetiredReceiptKeys(known,[],token).Contains(structured.Key));
        foreach(string input in new[]{structured.Input.Replace(LocalDungeonDropRules.PickupVersion,"future"),
            structured.Input.Replace("01234567","81234567"),"{"})
            Check.Equal(0,MySqlStateStore.SelectRetiredReceiptKeys(
                known.SetItem(structured.Key,structured with {Input=input}),[],token).Count);

        var profile=LocalGameplayProfile.Empty;
        var quest=new LocalActiveQuest(new string('A',64),[1],ImmutableHashSet.Create(Pickup(1500)));
        profile=profile with {Quests=profile.Quests with {Active=profile.Quests.Active.Add(123,quest)}};
        sql.CommandText="""
            UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=1;
            INSERT INTO local_character_receipt_archives(character_id,archive_no,created_at,block_count,payload_sha256,payload_gzip)
            VALUES(1,1,UNIX_TIMESTAMP()-8*86400,1,UNHEX(SHA2('old',256)),'old'),
                  (1,2,UNIX_TIMESTAMP()-6*86400,1,UNHEX(SHA2('keep',256)),'keep');
            INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json)
            WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<2100),
            keys_ AS (SELECT n,IF(n%10=0 AND n<>1500,CONCAT('keep:',n),CONCAT(@prefix,n)) k FROM numbers)
            SELECT /*+ SET_VAR(cte_max_recursion_depth=3000) */ 1,n,
              JSON_OBJECT(k,JSON_OBJECT('Key',k,'Input',REPEAT('p',8500),'Result','picked','Revision',9)) FROM keys_;
            """;
        sql.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(profile));
        sql.Parameters.AddWithValue("@prefix",Pickup(0)[..^1]);
        await sql.ExecuteNonQueryAsync(token);
        async Task Set(int no,params LocalRewardReceipt[] receipts)
        {
            using var edit=db.CreateCommand();
            edit.CommandText="UPDATE local_character_receipt_appends SET receipts_json=@raw WHERE character_id=1 AND append_no=@no";
            edit.Parameters.AddWithValue("@no",no);
            edit.Parameters.AddWithValue("@raw",JsonSerializer.SerializeToUtf8Bytes(receipts.ToDictionary(r=>r.Key)));
            await edit.ExecuteNonQueryAsync(token);
        }
        var source=JsonSerializer.Serialize(new {Source=LocalDungeonCombatRules.Source,Version=LocalDungeonCombatRules.Version});
        var ordinary="{\"RoomCleared\":false,\"DungeonCleared\":false}";
        await Set(1,new LocalRewardReceipt("permanent",Pickup(2001),"keep",9));
        await Set(2,new LocalRewardReceipt(Death(2),source,ordinary,9));
        await Set(3,new LocalRewardReceipt(Death(3),source,ordinary,9));
        await Set(4,stone,new LocalRewardReceipt("settlement","frozen","done",9));
        await Set(2001,new LocalRewardReceipt(Pickup(2001),Death(2),"picked",9));
        await Set(2002,new LocalRewardReceipt(Pickup(2002),Death(3),"picked",9));
        await Set(2003,new LocalRewardReceipt("quest-proof",Pickup(5),"keep",9));
        var start=(await store.ReadOfflineReceiptCandidatesAsync(0,8,token)).Single();
        Check.True(start.ExpiryDue);
        sql.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1 AND archive_no>2";
        // A player enters a dungeon after the first commit. Restart from the
        // new generation with a different store, leaving no in-memory cursor.
        Check.True(await store.TryArchiveOfflineReceiptsAsync(start,token,
            ()=>Convert.ToInt32(sql.ExecuteScalar())>0) is null);
        Check.True(Convert.ToInt32(await sql.ExecuteScalarAsync(token))>0);
        Check.True(await store.TryArchiveOfflineReceiptsAsync(start,token) is null);
        store=new MySqlStateStore(lease,fastRuntimePath:true);
        var next=(await store.ReadOfflineReceiptCandidatesAsync(0,8,token)).Single();
        Check.False(next.ExpiryDue);
        Check.True(await store.TryArchiveOfflineReceiptsAsync(next,token) is not null);
        var saved=await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token);
        Check.Equal(216,saved.Count);
        foreach(int i in Enumerable.Range(1,210))
            if(i!=150) Check.True(saved.ContainsKey("keep:"+(i*10)));
        Check.Equal("done",saved["settlement"].Result);
        foreach(string key in new[]{"permanent","quest-proof",Pickup(5),Pickup(1500),Pickup(2001),Death(2)})
            Check.True(saved.ContainsKey(key));
        Check.False(saved.ContainsKey(Death(3)));
        Check.False(saved.ContainsKey(stoneKey));
        sql.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1 AND archive_no=2";
        Check.Equal(1,Convert.ToInt32(await sql.ExecuteScalarAsync(token)));
        await AppendAsync(lease,store,new("after-sweep","input","ok",10),token);
        Check.Equal(217,(await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token)).Count);
    }
}
