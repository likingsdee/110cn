using System.Text;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task UnchangedProfileBytes()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        await using var db=await database.Factory.OpenAsync(default);
        ushort id=account.Selected!.Id;
        var root=JsonNode.Parse(await ReadGameplayJson(db,id))!.AsObject();
        root["FutureProfile"]=new JsonObject { ["retained"]=true };
        byte[] original=Encoding.UTF8.GetBytes(" \n"+root.ToJsonString()+"\n ");
        await PutGameplayJson(db,id,original);
        using var query=db.CreateCommand();query.Parameters.AddWithValue("@id",id);
        query.CommandText="UPDATE local_entry_characters SET stats_json=@stats WHERE id=@id";
        byte[] stats=Encoding.UTF8.GetBytes(" { \"Values\" : {} , \"FutureStats\" : 7 } ");
        query.Parameters.AddWithValue("@stats",stats);Check.Equal(1,await query.ExecuteNonQueryAsync());
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var before=await store.ReadAssetsAsync(account,default);
        var receipt=new LocalRewardReceipt("unchanged-profile-grant","input","frozen");
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,3,new(0,0))],new(17),receipt);
        // Successful inventory-only changes must not rewrite the unrelated profile or stats.
        var result=await Write(store,account,before,next);
        Check.Bytes(original,await ReadGameplayJson(db,id));
        query.CommandText="SELECT stats_json FROM local_entry_characters WHERE id=@id";
        Check.Bytes(stats,(byte[])(await query.ExecuteScalarAsync())!);
        var cold=new MySqlStateStore(lease);
        var saved=await cold.ReadAssetsAsync(result.Account,default);
        Check.Equal(17L,saved.Gold);Check.Equal(3U,saved.Items.Single().Count);
        Check.True(ReferenceEquals(saved,LocalAssetsRules.PlanChange(result.Account,saved,[],[new(Stack,3,new(0,0))],new(17),receipt)));

        // A changed profile still persists in the same transaction and retains unknown roots.
        var profile=result.Account.Selected!.Gameplay with {Initialized=true};
        var changed=await Write(store,result.Account,saved,saved,profile);
        var written=JsonNode.Parse(await ReadGameplayJson(db,id))!.AsObject();
        Check.True(written["Initialized"]!.GetValue<bool>());
        Check.True(written["FutureProfile"]!["retained"]!.GetValue<bool>());
        var statsCharacter=changed.Account.Selected! with
            {Stats=new(changed.Account.Selected.Stats.Values.Add("strength",13))};
        using(var pending=await store.PrepareGameplayChangeAsync(changed.Account,changed.Assets,statsCharacter,changed.Assets,default))
        {
            pending.Commit();changed=(pending.ProposedAccount,pending.ProposedAssets);
        }
        Check.Equal(13L,(await cold.ReadLocalEntryAsync(changed.Account.OwnerGuid,changed.Account.Epoch,default)).Selected!.Stats.Get("strength"));
        byte[] committed=await ReadGameplayJson(db,id);
        var abandoned=LocalAssetsRules.PlanChange(changed.Account,changed.Assets,[],[],new(23),new("unchanged-profile-abandon","input","result"));
        using(var pending=await store.PrepareGameplayChangeAsync(changed.Account,changed.Assets,changed.Account.Selected!,abandoned,default))
            Check.Equal(40L,pending.ProposedAssets.Gold);
        Check.Bytes(committed,await ReadGameplayJson(db,id));
        Check.True(LocalItemRules.SameAssets(changed.Assets,await cold.ReadAssetsAsync(changed.Account,default)));
    }
}
