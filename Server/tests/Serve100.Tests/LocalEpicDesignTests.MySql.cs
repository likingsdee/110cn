using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalEpicDesignTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("MySQL epic-design136 atomically debits ticket preserves full UID core detail rejects forgeries rolls back and cold replays",Storage);
    }
    private static async Task Storage()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
        await using var db=await fixture.Factory.OpenAsync(default);using var sql=db.CreateCommand();
        sql.CommandText="""
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,500);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
            """;
        await sql.ExecuteNonQueryAsync();
        await using var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default);
        var store=new MySqlStateStore(lease);var owner=Guid.NewGuid();LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareCreateAsync(account,"Epic",new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new('D',64)),100,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        var(_,seed,catalog)=Fixture();
        sql.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id";
        sql.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(Fixture().Account.Selected!.Gameplay));sql.Parameters.AddWithValue("@id",account.Selected!.Id);
        await sql.ExecuteNonQueryAsync();sql.Parameters.Clear();
        foreach(var row in seed.Items)
        {
            sql.CommandText="""
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES('local',@character,@uid,@template,@count,@location,@slot,@attributes,@raw,@detail)
                """;
            sql.Parameters.AddWithValue("@character",account.Selected!.Id);sql.Parameters.AddWithValue("@uid",row.InstanceId.ToString("N"));
            sql.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(row.Template));sql.Parameters.AddWithValue("@count",row.Count);
            sql.Parameters.AddWithValue("@location",row.Location);sql.Parameters.AddWithValue("@slot",row.Slot);sql.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
            sql.Parameters.AddWithValue("@raw",row.Raw119.ToArray());sql.Parameters.AddWithValue("@detail",row.Detail.ToArray());await sql.ExecuteNonQueryAsync();sql.Parameters.Clear();
        }
        account=await store.ReadLocalEntryAsync(owner,account.Epoch,default);var before=await store.ReadAssetsAsync(account,default);
        var original=before.Items.Single(x=>x.Slot==9);var source=before.Items.Single(x=>x.Slot==65);
        var plan=LocalEpicDesignRules.Plan(account,before,Request(),catalog,Now);var epicStore=(ILocalEpicDesignStore)store;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await store.PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,default);});
        var forged=plan with {Assets=plan.Assets with {Items=plan.Assets.Items.Select(x=>x.InstanceId==original.InstanceId?x with {Detail=[]}:x).ToImmutableArray()}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await epicStore.PrepareEpicDesignAsync(account,before,forged,default);});
        using(await epicStore.PrepareEpicDesignAsync(account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,default)));
        sql.CommandText="CREATE TRIGGER fail_epic_design BEFORE UPDATE ON local_item_assets FOR EACH ROW BEGIN IF NEW.template_json<>OLD.template_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='epic rollback'; END IF; END";
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await epicStore.PrepareEpicDesignAsync(account,before,plan,default);});
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,default)));
        sql.CommandText="DROP TRIGGER fail_epic_design";await sql.ExecuteNonQueryAsync();
        var oldAccount=account;
        var executor=new LocalEpicDesignExecutor(store,epicStore,catalog,new FoundationExecutor(),()=>Now);
        CommandContext Context(LocalEpicDesignReplay? replay=null)=>new(owner,new(true,1,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),before)
            .SetItems(replay is null?[]:new[]{KeyValuePair.Create<Type,IModuleState>(typeof(LocalEpicDesignReplay),replay)})));
        var effect=await executor.ExecuteAsync(Request(),Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var outcome=(LocalEpicDesignOutcome)prepared.Success.Outcome!;Check.Equal(LocalEpicDesignStatus.Used,outcome.Result);
            account=outcome.Account;before=outcome.Assets!;
            var replay=await executor.ExecuteAsync(Request(),Context(outcome.Replay),default);
            Check.Equal(LocalEpicDesignStatus.Replay,((LocalEpicDesignOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        }
        var coldStore=new MySqlStateStore(lease);account=await coldStore.ReadLocalEntryAsync(owner,account.Epoch,default);
        var restored=await coldStore.ReadAssetsAsync(account,default);var converted=restored.Items.Single(x=>x.Slot==9);
        Check.Equal(original.InstanceId,converted.InstanceId);Check.Equal(101u,converted.Template.TemplateId);Check.Equal(original.Attributes,converted.Attributes);
        Check.Bytes(ReplacedCore(original,101),converted.Raw119.ToArray());Check.True(LocalItemRules.Bytes(original.Detail,converted.Detail));
        Check.Equal(source.InstanceId,restored.Items.Single(x=>x.Slot==65).InstanceId);Check.Equal(1u,restored.Items.Single(x=>x.Slot==65).Count);
        Check.Equal(seed.Revision+1,restored.Revision);Check.Equal(500L,restored.Cera);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await store.ReadAssetsAsync(oldAccount,default);});
        before=restored;var duplicate=await executor.ExecuteAsync(Request(),Context(),default);
        Check.Equal(LocalEpicDesignStatus.Rejected,((LocalEpicDesignOutcome)duplicate.Outcome!).Result);Check.True(duplicate.Prepared is null);
        Check.True(LocalItemRules.SameAssets(restored,await coldStore.ReadAssetsAsync(account,default)));
    }
}
