using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private const int ReceiptFixtureMiB=1024*1024;

    private static async Task<byte[]> ReadReceiptFixture(MySqlConnection db,ushort character)
        => await ReceiptHistoryTestData.ReadAsync(db, character);

    private static async Task PutReceiptFixture(MySqlConnection db,ushort character,byte[] bytes)
    {
        Check.True(bytes.Length is >0 and <=34*ReceiptFixtureMiB,"Receipt fixture exceeds its 34 MiB bound");
        using var command=db.CreateCommand();
        command.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=@id";
        command.Parameters.AddWithValue("@id",character);
        await command.ExecuteNonQueryAsync();
        command.CommandText="UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=@id";
        command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=bytes;
        Check.Equal(1,await command.ExecuteNonQueryAsync());
    }

    private static void CheckReceiptAppend(byte[] original,byte[] appended)
    {
        int close=Array.LastIndexOf(original,(byte)'}');
        Check.True(close>=0 && appended.Length>original.Length);
        Check.True(original.AsSpan(0,close).SequenceEqual(appended.AsSpan(0,close)),"Append rewrote the original receipt prefix");
        Check.True(original.AsSpan(close).SequenceEqual(appended.AsSpan(appended.Length-(original.Length-close))),
            "Append rewrote the original closing brace or trailing whitespace");
    }

    private static async Task ReceiptJsonIntegrity()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        ushort character=account.Selected!.Id;
        await using var db=await database.Factory.OpenAsync(default);
        var old=new LocalRewardReceipt("legacy:\"\\中文","input\n中文}","result\t\\",1);
        string payload=new('H',65000);
        var history=Enumerable.Range(0,214).ToImmutableDictionary(i=>$"history:{i}",
            i=>new LocalRewardReceipt($"history:{i}",payload,"old",1)).Add(old.Key,old);
        // Historic ordering, escapes and whitespace are independent of the current writer.
        byte[] original=Encoding.UTF8.GetBytes(" \n"+JsonSerializer.Serialize(history)+" \t\r\n");
        Check.True(original.Length>13*ReceiptFixtureMiB && original.Length<14*ReceiptFixtureMiB);
        await PutReceiptFixture(db,character,original);
        var before=await store.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameReceipt(old,before.Receipts[old.Key]));
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(7),new("new:\"中文","source","result"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Check.Equal(history.Count+1,abandoned.ProposedAssets.Receipts.Count);
        Check.Bytes(original,await ReadReceiptFixture(db,character));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));

        var committed=await Write(store,account,before,next);account=committed.Account;before=committed.Assets;
        byte[] committedBytes=await ReadReceiptFixture(db,character);
        CheckReceiptAppend(original,committedBytes);
        Check.Equal(7L,before.Gold);
        var attempted=LocalAssetMutations.PlanChange(account,before,[],[new(Stack,1,new(0,0))],new(3),
            new("suffix-rollback","source","result"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,attempted,default))
        {
            Check.Equal(before.Receipts.Count+1,abandoned.ProposedAssets.Receipts.Count);
            Check.Equal(10L,abandoned.ProposedAssets.Gold);
        }
        Check.Bytes(committedBytes,await ReadReceiptFixture(db,character));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));

        using(var sql=db.CreateCommand())
        {
            sql.CommandText=FormattableString.Invariant($"""
                CREATE TRIGGER reject_suffix_item BEFORE INSERT ON local_item_assets FOR EACH ROW
                BEGIN
                    IF NOT EXISTS(SELECT 1 FROM local_character_receipt_appends WHERE character_id=NEW.character_id
                            AND LOCATE(_binary 'suffix-rollback',receipts_json)>0)
                        OR NOT EXISTS(SELECT 1 FROM local_entry_characters WHERE id=NEW.character_id
                            AND revision={checked(before.Revision+1)} AND gold=10) THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='receipt or wallet had not been written';
                    END IF;
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='suffix rollback';
                END
                """);
            await sql.ExecuteNonQueryAsync();
            try
            {
                using var failed=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,attempted,default);
                throw new InvalidOperationException("The late item fault did not run");
            }
            catch(LocalEntryPersistenceException error)
            {
                var native=error.InnerException as MySqlException ?? throw new InvalidOperationException("Missing native MySQL fault",error);
                Check.Equal("AssetsPrepare",error.Phase);Check.Equal(1644,native.Number);
                Check.Equal("45000",native.SqlState);Check.Equal("suffix rollback",native.Message);
            }
            sql.CommandText="DROP TRIGGER reject_suffix_item";
            await sql.ExecuteNonQueryAsync();
            sql.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry";
            Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync()));
            sql.CommandText="""
                CREATE TABLE receipt_observer(old_key VARCHAR(64),new_key VARCHAR(64)) ENGINE=InnoDB;
                CREATE TRIGGER observe_receipts AFTER INSERT ON local_character_receipt_appends FOR EACH ROW
                INSERT INTO receipt_observer VALUES(
                    JSON_UNQUOTE(JSON_EXTRACT(CONVERT(_binary '{}' USING utf8mb4),'$.observed.Key')),
                    JSON_UNQUOTE(JSON_EXTRACT(CONVERT(NEW.receipts_json USING utf8mb4),'$.observed.Key')));
                """;
            await sql.ExecuteNonQueryAsync();
        }
        Check.Bytes(committedBytes,await ReadReceiptFixture(db,character));
        var reopened=new MySqlStateStore(lease);
        Check.True(LocalItemRules.SameAssets(before,await reopened.ReadAssetsAsync(account,default)));

        next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("observed","source","result"));
        committed=await Write(store,account,before,next);account=committed.Account;before=committed.Assets;
        byte[] observed=await ReadReceiptFixture(db,character);
        CheckReceiptAppend(committedBytes,observed);
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT old_key,new_key FROM receipt_observer";
            await using(var row=await sql.ExecuteReaderAsync())
            {
                Check.True(await row.ReadAsync());Check.True(row.IsDBNull(0));Check.Equal("observed",row.GetString(1));
                Check.True(!await row.ReadAsync());
            }
            sql.CommandText="DROP TRIGGER observe_receipts";
            await sql.ExecuteNonQueryAsync();
            sql.CommandText="SELECT JSON_VALID(CONVERT(receipts_json USING utf8mb4)),COLLATION(receipts_json) FROM local_character_receipts WHERE character_id=@id";
            sql.Parameters.AddWithValue("@id",character);
            await using var saved=await sql.ExecuteReaderAsync();
            Check.True(await saved.ReadAsync());Check.Equal(1L,saved.GetInt64(0));Check.Equal("binary",saved.GetString(1));
        }
        Check.True(LocalItemRules.SameAssets(before,await reopened.ReadAssetsAsync(account,default)));

        // Equal owner, revision and receipt count cannot authorize changed contents.
        var changed=before.Receipts.SetItem(old.Key,old with {Result="externally changed"});
        byte[] changedBytes=JsonSerializer.SerializeToUtf8Bytes(changed);
        await PutReceiptFixture(db,character,changedBytes);
        Check.Equal("externally changed",(await store.ReadAssetsAsync(account,default)).Receipts[old.Key].Result);
        next=LocalAssetMutations.PlanChange(account,before,[],[],new(3),new("later","source","result"));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.Bytes(changedBytes,await ReadReceiptFixture(db,character));
        await PutReceiptFixture(db,character,observed);

        using(var sql=db.CreateCommand())
        {
            // Mutate the actual new row in MySQL's native trigger rather than issuing a second UPDATE.
            sql.CommandText="""
                CREATE TRIGGER corrupt_receipts BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
                SET NEW.receipts_json=_binary '{}'
                """;
            await sql.ExecuteNonQueryAsync();
            try
            {
                using var failed=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
                throw new InvalidOperationException("The mutated receipt row passed append readback");
            }
            catch(InvalidDataException error)
            {
                Check.Equal("Stored receipt block differs from the authorized append.",error.Message);
            }
            sql.CommandText="DROP TRIGGER corrupt_receipts";
            await sql.ExecuteNonQueryAsync();
        }
        Check.Bytes(observed,await ReadReceiptFixture(db,character));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        await PutReceiptFixture(db,character,"null"u8.ToArray());
        await Throws<InvalidDataException>(async()=>await store.ReadAssetsAsync(account,default));
        await PutReceiptFixture(db,character,observed);

        var replacement=MySqlLocalEntryTests.Commit(await reopened.PrepareLoginAsync(Guid.NewGuid(),default));
        replacement=MySqlLocalEntryTests.Commit(await reopened.PrepareSaveAsync(replacement,
            replacement with {Phase=LocalEntryPhase.TownReady,Selected=replacement.Characters.Single()},false,default));
        Check.Equal(checked(account.Epoch+1),replacement.Epoch);
        await Throws<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(account,default));
        var recovered=await new MySqlStateStore(lease).ReadAssetsAsync(replacement,default);
        Check.Equal(before.Gold,recovered.Gold);
        Check.Equal(before.Receipts.Count,recovered.Receipts.Count);
        Check.True(LocalItemRules.SameReceipt(before.Receipts["observed"],recovered.Receipts["observed"]));
        Check.Bytes(observed,await ReadReceiptFixture(db,character));
    }

    private static async Task ReceiptJsonBudget()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        ushort character=account.Selected!.Id;
        await using var db=await database.Factory.OpenAsync(default);
        // Individual receipts remain bounded even though their history exceeds 32 MiB.
        string payload=new('A',65000);
        var history=Enumerable.Range(0,520).ToImmutableDictionary(i=>$"large:{i}",
            i=>new LocalRewardReceipt($"large:{i}",payload,"old",1));
        byte[] original=JsonSerializer.SerializeToUtf8Bytes(history);
        Check.True(original.Length>32*ReceiptFixtureMiB && original.Length<33*ReceiptFixtureMiB);
        await PutReceiptFixture(db,character,original);
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("beyond-budget","source","frozen"));
        var result=await Write(store,account,before,next);
        var restored=await new MySqlStateStore(lease).ReadAssetsAsync(result.Account,default);
        Check.Equal(521,restored.Receipts.Count);Check.True(LocalItemRules.SameAssets(result.Assets,restored));
        Check.Equal(before.Gold+1,restored.Gold);
        Check.Equal("frozen",restored.Receipts["beyond-budget"].Result);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,restored.Receipts[pair.Key]));
        CheckReceiptAppend(original,await ReadReceiptFixture(db,character));
    }

    private static async Task ReceiptJsonAppendBoundaries()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        ushort character=account.Selected!.Id;
        await using var db=await database.Factory.OpenAsync(default);
        var legacy=new LocalRewardReceipt("legacy:中文",new string('界',25000),new string('B',32000),1);
        var history=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(legacy.Key,legacy);
        byte[] original=JsonSerializer.SerializeToUtf8Bytes(history,new JsonSerializerOptions
            {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        Check.True(original.Length>64*1024);
        await PutReceiptFixture(db,character,original);
        var before=await store.ReadAssetsAsync(account,default);

        int maxSegments=0;
        bool crossedOldSegmentLimit=false;
        string input=new('A',600);
        for(int i=0;i<140;i++)
        {
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),
                new($"append:{i}",input,$"tail-marker-{i}"));
            var result=await Write(store,account,before,next);account=result.Account;before=result.Assets;
            if(i is >=123 and <=127)
            {
                await using var transaction=await db.BeginTransactionAsync();
                var (_,memo)=await store.ReadReceiptJsonAsync(db,transaction,character,default);
                int segments=checked(memo!.ChunkCount+1);
                Check.Equal(i+2,segments);
                Check.True(memo.Segments.IsEmpty&&memo.SegmentDigests.IsEmpty,
                    "A warm receipt memo must not retain historical physical documents or per-document digests");
                Check.Equal(32,memo.Generation.Length);
                Check.True(memo.RetainedBytes<=32*ReceiptFixtureMiB);
                if(segments>128)crossedOldSegmentLimit=true;
                maxSegments=Math.Max(maxSegments,segments);
            }
        }
        Check.True(crossedOldSegmentLimit,"The append sequence did not cross the old 128-segment boundary");
        var restored=await new MySqlStateStore(lease).ReadAssetsAsync(account,default);
        Check.Equal(141,restored.Receipts.Count);Check.Equal(140L,restored.Gold);
        Check.True(LocalItemRules.SameAssets(before,restored));Check.True(LocalItemRules.SameReceipt(legacy,restored.Receipts[legacy.Key]));
        byte[] raw=await ReadReceiptFixture(db,character);
        CheckReceiptAppend(original,raw);

        string json=Encoding.UTF8.GetString(raw);
        string changed=json.Replace("tail-marker-139","TAIL-marker-139",StringComparison.Ordinal);
        byte[] edited=Encoding.UTF8.GetBytes(changed);
        Check.True(!raw.AsSpan().SequenceEqual(edited));Check.Equal(raw.Length,edited.Length);
        await PutReceiptFixture(db,character,edited);
        Check.Equal("TAIL-marker-139",(await store.ReadAssetsAsync(account,default)).Receipts["append:139"].Result);
        var rejected=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("stale-append","source","result"));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,rejected,default);});
        Check.Bytes(edited,await ReadReceiptFixture(db,character));

        using var sql=db.CreateCommand();
        sql.CommandText="CREATE INDEX receipt_size ON local_character_receipts ((OCTET_LENGTH(receipts_json)))";
        await sql.ExecuteNonQueryAsync();
        before=await store.ReadAssetsAsync(account,default);
        var indexed=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("indexed-append","source","result"));
        var final=await Write(store,account,before,indexed);
        Check.True(LocalItemRules.SameAssets(final.Assets,await new MySqlStateStore(lease).ReadAssetsAsync(final.Account,default)));
        byte[] finalBytes=await ReadReceiptFixture(db,character);
        CheckReceiptAppend(edited,finalBytes);
        sql.CommandText="SELECT character_id FROM local_character_receipts FORCE INDEX (receipt_size) WHERE OCTET_LENGTH(receipts_json)=@size";
        var size=sql.Parameters.AddWithValue("@size",edited.Length);
        Check.Equal((long)character,Convert.ToInt64(await sql.ExecuteScalarAsync()));
        size.Value=finalBytes.Length;
        Check.True(await sql.ExecuteScalarAsync() is null);
    }
}
