using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalBackgroundTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Background MySQL token debit permanent account directory selection rollback and cold restoration share one owner",Storage);}
    private static async Task Storage()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
        await using var db=await fixture.Factory.OpenAsync(default);using var sql=db.CreateCommand();
        sql.CommandText="INSERT INTO local_entry_accounts(account,phase) VALUES('local',5); INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0); INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1); UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";
        await sql.ExecuteNonQueryAsync();await using var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default);
        var store=new MySqlStateStore(lease);var owner=Guid.NewGuid();LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        Check.True(LocalBackgroundRules.Same(LocalBackgroundState.Empty,account.Backgrounds));
        using(var write=await store.PrepareCreateAsync(account,"Backgr",new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),100,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        var catalog=LocalBackgroundResources.Parse(CatalogText,new Dictionary<uint,(string,string)>{{490708649,(SourceText,new string('B',64))}});var now=DateTimeOffset.UtcNow;
        var before=await store.ReadAssetsAsync(account,default);var seeded=LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(catalog.GetSource(490708649)!.Template,2,now)],new(),preferQuickSlots:false);
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,seeded,default)){write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var source=before.Items.Single();var plan=LocalBackgroundRules.PlanUnlock(account,before,new(1,source.Slot,0),catalog,new Towns(),now.ToUnixTimeMilliseconds());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan.Assets,default);});
        sql.CommandText="CREATE TRIGGER fail_background BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.backgrounds_json<>OLD.backgrounds_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='background rollback'; END IF; END";await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await store.PrepareBackgroundUnlockAsync(account,before,plan,default);});
        Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,default)));
        sql.CommandText="DROP TRIGGER fail_background";await sql.ExecuteNonQueryAsync();
        long time=now.ToUnixTimeMilliseconds();var executor=new LocalBackgroundExecutor(store,store,store,catalog,new Towns(),new FoundationExecutor(),()=>time);
        CommandContext Context(LocalAccountSnapshot current,LocalAssetsSnapshot currentAssets,LocalBackgroundReplay? replay=null)
            =>new(owner,new(true,1,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),current).Add(typeof(LocalAssetsSnapshot),currentAssets)
                .SetItems(replay is null?[]:new[]{KeyValuePair.Create<Type,IModuleState>(typeof(LocalBackgroundReplay),replay)})));
        var expired=await executor.ExecuteAsync(plan.Request,Context(account,before),default);
        using(var write=expired.Prepared!)
        {
            time=2000000000000;var rejected=write.Commit();Check.True(rejected?.Outcome is LocalBackgroundOutcome{Result:LocalBackgroundStatus.Rejected});
        }
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));time=now.ToUnixTimeMilliseconds();
        var used=await executor.ExecuteAsync(plan.Request,Context(account,before),default);LocalBackgroundOutcome outcome;
        using(var write=used.Prepared!){Check.True(write.Commit() is null);outcome=(LocalBackgroundOutcome)write.Success.Outcome!;account=outcome.Account;}
        var repeated=await executor.ExecuteAsync(plan.Request,Context(account,outcome.Assets!,outcome.Replay),default);
        Check.True(repeated.Prepared is null);Check.Equal(LocalBackgroundStatus.Replay,((LocalBackgroundOutcome)repeated.Outcome!).Result);
        var cold=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner,account.Epoch,default);var saved=await store.ReadAssetsAsync(cold,default);
        Check.Equal(1u,saved.Items.Single().Count);Check.Equal(source.InstanceId,saved.Items.Single().InstanceId);Check.Equal(1,cold.Backgrounds.Owned.Length);
        Check.Equal(before.AccountRevision+1,saved.AccountRevision);Check.Equal(before.Revision+1,saved.Revision);Check.Equal((byte)0,cold.Backgrounds.SelectedGroup);
        Check.Throws<InvalidDataException>(()=>LocalBackgroundRules.PlanUnlock(cold,saved,new(2,source.Slot,0),catalog,new Towns(),now.ToUnixTimeMilliseconds()));
        using(var write=await store.PrepareSaveAsync(cold,cold with{Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){write.Commit();account=write.Proposed;}
        sql.CommandText="CREATE TRIGGER fail_background_select BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.background_group<>OLD.background_group THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='background selection rollback'; END IF; END";await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await store.PrepareBackgroundSelectionAsync(account,1,3,catalog,default);});
        Check.Equal((byte)0,(await store.ReadLocalEntryAsync(owner,account.Epoch,default)).Backgrounds.SelectedGroup);
        sql.CommandText="DROP TRIGGER fail_background_select";await sql.ExecuteNonQueryAsync();var prior=account;
        using(var write=await store.PrepareBackgroundSelectionAsync(account,1,3,catalog,default)){write.Commit();account=write.Proposed;}
        Check.Equal(prior.AssetRevision+1,account.AssetRevision);Check.Equal(prior.Characters.Single().Revision,account.Characters.Single().Revision);
        var selected=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner,account.Epoch,default);Check.Equal((byte)1,selected.Backgrounds.SelectedGroup);Check.Equal((ushort)3,selected.Backgrounds.SelectedId);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareBackgroundSelectionAsync(prior,0,0,catalog,default);});
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        Check.True(LocalBackgroundRules.Same(selected.Backgrounds,account.Backgrounds));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareBackgroundSelectionAsync(selected,0,0,catalog,default);});
    }
}
