using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class SocialTransferMySqlTests
{
    private static async Task WeiyangTrade()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);
        var rows=new[]{LocalPlayerTradeTests.WeiyangItem(),LocalPlayerTradeTests.WeiyangItem(1),LocalPlayerTradeTests.WeiyangItem(2)};
        var policy=new LocalPlayerTradeTests.WeiyangPolicy(rows);store.BindAssetCarryPolicy(policy);
        var grant=new LocalAssetGrant(LocalPlayerTradeTests.Stack,1,new(0,0));
        var first=await CreateParticipant(store,"cloud:31","WeiyangSender",10000,grant,token);
        var second=await CreateParticipant(store,"cloud:32","WeiyangReceiver",10000,grant,token);
        // Fixture-only inserts into the freshly generated isolated schema. No player data is used.
        await using(var db=await database.Factory.OpenAsync(token))
        await using(var tx=await db.BeginTransactionAsync(token))
        {
            foreach(var row in rows)
            {
                using var insert=db.CreateCommand();insert.Transaction=tx;
                insert.CommandText="""
                    INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                    INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES('cloud:31',@character,@instance,@template,1,@location,@slot,@attributes,@core,'')
                    """;
                if(row.Location==48)insert.CommandText+="; INSERT INTO local_asset_position_registry(account,location,slot) VALUES('cloud:31',48,@slot)";
                insert.Parameters.AddWithValue("@uid",row.InstanceId.ToByteArray(bigEndian:true));insert.Parameters.AddWithValue("@instance",row.InstanceId.ToString("N"));
                insert.Parameters.AddWithValue("@character",row.Location==48?null:first.Account.Selected!.Id);
                insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(row.Template));insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
                insert.Parameters.AddWithValue("@location",row.Location);insert.Parameters.AddWithValue("@slot",row.Slot);insert.Parameters.AddWithValue("@core",row.Raw119.ToArray());
                await insert.ExecuteNonQueryAsync(token);
            }
            await tx.CommitAsync(token);
        }
        first=await store.ReadSocialParticipantAsync(first.Account,token);
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),rows.Select((row,n)=>new LocalPlayerTradeOffer((ushort)(n+3),row,1)).ToImmutableArray(),[],0,0,1770000000);
        var plan=LocalPlayerTradeRules.Plan(first,second,proof,policy);
        string before=await Facts();
        using(var rollback=await store.PrepareSocialTransferAsync(plan,token)){}
        Check.Equal(before,await Facts());
        await Sql("CREATE TRIGGER fail_weiyang_trade BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.account='cloud:32' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='trade rollback'; END IF; END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareSocialTransferAsync(plan,token);});
            Check.Equal(before,await Facts());
        }
        finally{await Sql("DROP TRIGGER fail_weiyang_trade");}
        using(var write=await store.PrepareSocialTransferAsync(plan,token))
        {write.Commit();first=write.ProposedSender;second=write.ProposedRecipient;}
        Check.Equal(plan.Sender.Account.AssetRevision+1,first.Account.AssetRevision);Check.Equal(plan.Recipient.Account.AssetRevision+1,second.Account.AssetRevision);
        foreach(var row in rows)
        {
            var received=second.Assets!.Items.Single(r=>r.InstanceId==row.InstanceId);
            Check.Equal(row.Location,received.Location);Check.Equal(row.Attributes.WeiyangOdd,received.Attributes.WeiyangOdd);
            Check.Equal(row.Attributes.WeiyangCompass,received.Attributes.WeiyangCompass);
            if(row.Location==48){Check.Equal(1,received.Attributes.TradeState!.Completed);Check.True(LocalPlayerTradeRules.OfferRejection(received,1,policy,1770000000) is not null);}
        }
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareSocialTransferAsync(plan,token);});
        var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(policy);
        Check.Equal(JsonSerializer.Serialize(first),JsonSerializer.Serialize(await cold.ReadSocialParticipantAsync(first.Account,token)));
        Check.Equal(JsonSerializer.Serialize(second),JsonSerializer.Serialize(await cold.ReadSocialParticipantAsync(second.Account,token)));
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var query=db.CreateCommand();query.CommandText="SELECT COUNT(*) FROM local_asset_position_registry WHERE location=48 AND account='cloud:32'";
            Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
            query.CommandText="SELECT COUNT(*) FROM local_item_assets WHERE location=48 AND account='cloud:32' AND character_id IS NULL";
            Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        }
        async Task<string> Facts()=>JsonSerializer.Serialize(new {first=await store.ReadSocialParticipantAsync(first.Account,token),second=await store.ReadSocialParticipantAsync(second.Account,token)});
        async Task Sql(string sql){await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);}
    }
}
