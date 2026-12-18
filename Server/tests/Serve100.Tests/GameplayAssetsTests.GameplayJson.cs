using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task<byte[]> ReadGameplayJson(MySqlConnection db,ushort character)
    {
        using var command=db.CreateCommand();
        command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE account='local' AND id=@id";
        command.Parameters.AddWithValue("@id",character);
        return await command.ExecuteScalarAsync() as byte[] ?? throw new InvalidDataException("Missing gameplay BLOB");
    }
    private static async Task PutGameplayJson(MySqlConnection db,ushort character,byte[] json)
    {
        Check.True(json.Length is >0 and <=1024*1024,"Gameplay fixture exceeds its one MiB bound");
        using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=@json WHERE account='local' AND id=@id";
        command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=json;
        command.Parameters.AddWithValue("@id",character);
        Check.Equal(1,await command.ExecuteNonQueryAsync());
    }
    private static void AssertUnknownRoot(byte[] json)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        Check.True(root.TryGetProperty("LegacyAssetExtension",out var legacy),"Inventory save erased an unknown persisted gameplay field");
        Check.Equal("保留原始事实",legacy.GetProperty("note").GetString());
        Check.Equal("18446744073709551615",legacy.GetProperty("large").GetRawText());
        var nested=legacy.GetProperty("nested");
        Check.Equal(3,nested.GetArrayLength());
        Check.Equal(JsonValueKind.Null,nested[0].ValueKind);
        Check.Equal(JsonValueKind.False,nested[1].ValueKind);
        Check.Equal("preserved-fixture",nested[2].GetProperty("UID").GetString());
        Check.Equal(JsonValueKind.Null,root.GetProperty("UnrecognizedNull").ValueKind);
        Check.Equal(JsonValueKind.False,root.GetProperty("UnrecognizedFlag").ValueKind);
    }
    private static async Task<byte[]> SeedGameplayExtensions(MySqlConnection db,ushort character)
    {
        var root=JsonNode.Parse(await ReadGameplayJson(db,character))!.AsObject();
        root["LegacyAssetExtension"]=JsonNode.Parse("""{"note":"保留原始事实","large":18446744073709551615,"nested":[null,false,{"UID":"preserved-fixture"}]}""");
        root["UnrecognizedNull"]=null;root["UnrecognizedFlag"]=false;root["CharacterRename"]=null;
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(root);
        await PutGameplayJson(db,character,json);
        return json;
    }
    private static async Task GameplayUnknownRoot()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        await using var db=await database.Factory.OpenAsync(default);
        var initial=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,4,new(0,0))));
        account=initial.Account;before=initial.Assets;ushort character=account.Selected!.Id;
        byte[] original=await SeedGameplayExtensions(db,character);
        // Typed loading currently accepts these persisted extensions; it must be read-only.
        before=await store.ReadAssetsAsync(account,default);Check.Bytes(original,await ReadGameplayJson(db,character));
        var item=before.Items.Single();var plan=LocalAssetsRules.Plan(account,before,Move(item,2,0,item.Count)).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default)){}
        Check.Bytes(original,await ReadGameplayJson(db,character));
        using(var command=db.CreateCommand())
        {
            // The final cargo UPDATE follows the temporary slot and the role JSON write.
            command.CommandText=FormattableString.Invariant($"""
                CREATE TRIGGER reject_json_move BEFORE UPDATE ON local_item_assets FOR EACH ROW
                BEGIN
                    IF OLD.location=255 AND NEW.location=2 AND NEW.slot=0 THEN
                        IF NOT EXISTS(SELECT 1 FROM local_entry_characters WHERE id=NEW.character_id AND revision={checked(before.Revision+1)}) THEN
                            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gameplay row had not been written';
                        END IF;
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='isolated move fault';
                    END IF;
                END
                """);
            await command.ExecuteNonQueryAsync();
            try
            {
                using var failed=await store.PrepareAssetsAsync(account,before,plan,default);
                throw new InvalidOperationException("Cargo update did not hit the MySQL fault");
            }
            catch(LocalEntryPersistenceException error)
            {
                var sql=error.InnerException as MySqlException ?? throw new InvalidOperationException("Missing native MySQL fault",error);
                Check.Equal("AssetsPrepare",error.Phase);Check.Equal(1644,sql.Number);
                Check.Equal("45000",sql.SqlState);Check.Equal("isolated move fault",sql.Message);
            }
            command.CommandText="DROP TRIGGER reject_json_move";
            await command.ExecuteNonQueryAsync();
        }
        Check.Bytes(original,await ReadGameplayJson(db,character));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var write=await store.PrepareAssetsAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        byte[] moved=await ReadGameplayJson(db,character);AssertUnknownRoot(moved);
        Check.Bytes(original,moved); // Inventory changes preserve the entire unchanged profile, including explicit nulls.
        var retired=account;
        var reloaded=new MySqlStateStore(lease);LocalAccountSnapshot login;
        using(var write=await reloaded.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();login=write.Proposed;}
        using(var select=await reloaded.PrepareSaveAsync(login,login with {Phase=LocalEntryPhase.TownReady,Selected=login.Characters[0]},false,default))
        {select.Commit();account=select.Proposed;}
        Check.Equal(checked(retired.Epoch+1),account.Epoch);
        Check.True(retired.OwnerGuid!=account.OwnerGuid);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadAssetsAsync(retired,default));
        var restored=await reloaded.ReadAssetsAsync(account,default);
        Check.Equal(item.InstanceId,restored.Items.Single().InstanceId);Check.Equal((byte)2,restored.Items.Single().Location);
        Check.Equal(item.Count,restored.Items.Single().Count);
        Check.Bytes(moved,await ReadGameplayJson(db,character));
        var reward=LocalAssetsRules.PlanChange(account,restored,[],[],new(3),new("json-extension-reward","input","result"));
        var rewarded=await Write(reloaded,account,restored,reward);
        AssertUnknownRoot(await ReadGameplayJson(db,character));
        Check.Equal(restored.Gold+3,rewarded.Assets.Gold);
        Check.Equal("result",rewarded.Assets.Receipts["json-extension-reward"].Result);
        Check.True(LocalItemRules.SameAssets(rewarded.Assets,await new MySqlStateStore(lease).ReadAssetsAsync(rewarded.Account,default)));
    }
    private static async Task GameplayKnownReplacement()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);var before=await store.ReadAssetsAsync(account,default);
        await using var db=await database.Factory.OpenAsync(default);
        var active=account.Selected!.Gameplay with {Quests=LocalQuestState.Empty with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(17,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}};
        var added=await Write(store,account,before,before,active);account=added.Account;before=added.Assets;
        await SeedGameplayExtensions(db,account.Selected!.Id);
        var completed=account.Selected.Gameplay with {Quests=account.Selected.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty,Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(17,1)}};
        var saved=await Write(store,account,before,before,completed);
        byte[] json=await ReadGameplayJson(db,account.Selected.Id);AssertUnknownRoot(json);
        using var document=JsonDocument.Parse(json);var quests=document.RootElement.GetProperty("Quests");
        Check.True(!document.RootElement.TryGetProperty("CharacterRename",out _),"Changed profiles must not restore omitted known state as an unknown extension");
        Check.True(!quests.GetProperty("Active").TryGetProperty("17",out _));Check.Equal(1,quests.GetProperty("Cleared").GetProperty("17").GetInt32());
        var restored=await new MySqlStateStore(lease).ReadLocalEntryAsync(saved.Account.OwnerGuid,saved.Account.Epoch,default);
        Check.True(!restored.Selected!.Gameplay.Quests.Active.ContainsKey(17));Check.Equal((byte)1,restored.Selected.Gameplay.Quests.Cleared[17]);
        Check.Bytes(json,await ReadGameplayJson(db,account.Selected.Id));
    }
}
