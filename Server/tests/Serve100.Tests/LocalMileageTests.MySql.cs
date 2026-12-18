using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalMileageTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("MySQL mileage item credit atomically debits source rolls back SQL failure and survives cold account reads",WalletStorage);
        yield return("MySQL published account V2 migration preserves old facts defaults both new campaign states and is restartable",MigrationStorage);
    }
    private static async Task<MySqlWriteLease> ActivateMileage(MySqlTestDatabase fixture)
    {
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
        await using var db=await fixture.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText="""
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,500);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
            """;
        await command.ExecuteNonQueryAsync();
        return await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default);
    }
    private static async Task WalletStorage()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();await using var lease=await ActivateMileage(fixture);
        var store=new MySqlStateStore(lease);var owner=Guid.NewGuid();LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var characterTemplate=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64));
        using(var write=await store.PrepareCreateAsync(account,"Mileage",characterTemplate,100,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);Check.Equal(LocalMileageWallet.Empty,before.Mileage);
        var template=new LocalItemTemplate(820201,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64))
            {PvfGiftItem=true,ResourceExpiration=2000000000};
        var now=DateTimeOffset.UtcNow;
        var seed=LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(template,2,now)],new(),preferQuickSlots:false);
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,seed,default)){write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        var source=before.Items.Single();var definition=new LocalMileageItemDefinition(template,600,["village","seria room"]);
        var plan=LocalMileageItemRules.Plan(account,before,new(1,source.Slot,0),definition,new Towns(),now.ToUnixTimeMilliseconds()) with {Catalog=new MileageItems(definition)};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan.Assets,default);});
        await using var db=await fixture.Factory.OpenAsync(default);using var sql=db.CreateCommand();
        sql.CommandText="CREATE TRIGGER fail_mileage BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.mileage<>OLD.mileage THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mileage rollback'; END IF; END";
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await ((ILocalMileageStore)(object)store).PrepareMileageItemAsync(account,before,plan,default);});
        var cold=new MySqlStateStore(lease);var rolledBackAccount=await cold.ReadLocalEntryAsync(owner,account.Epoch,default);
        var rolledBack=await cold.ReadAssetsAsync(rolledBackAccount,default);Check.True(LocalItemRules.SameAssets(before,rolledBack));
        sql.CommandText="DROP TRIGGER fail_mileage";await sql.ExecuteNonQueryAsync();
        var oldAccount=account;
        using(var write=await ((ILocalMileageStore)(object)store).PrepareMileageItemAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;}
        var restoredAccount=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner,account.Epoch,default);
        var restored=await new MySqlStateStore(lease).ReadAssetsAsync(restoredAccount,default);
        Check.Equal(new LocalMileageWallet(600,0,0),restored.Mileage);Check.Equal(restored.Mileage,restoredAccount.Mileage);
        Check.Equal(before.AccountRevision+1,restored.AccountRevision);Check.Equal(before.Revision+1,restored.Revision);
        Check.Equal(source.InstanceId,restored.Items.Single().InstanceId);Check.Equal(1u,restored.Items.Single().Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{_=await store.ReadAssetsAsync(oldAccount,default);});
        account=restoredAccount;before=restored;
        var catalog=new CartCatalog();var paid=new LocalCashBuySelection(820301,0,255,255){MileagePage=true};
        async Task Purchase(LocalCashBuySelection line,bool rollback=false)
        {
            var cart=LocalCashCartRules.Plan(account,before,[line],now,catalog,catalog,null);
            var proof=new LocalPremiumPurchase([line],now){QualitySeeds=cart.QualitySeeds};
            if(rollback)
            {
                sql.CommandText="CREATE TRIGGER fail_mileage_checkout BEFORE UPDATE ON local_entry_accounts FOR EACH ROW BEGIN IF NEW.mileage<OLD.mileage THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mileage checkout rollback'; END IF; END";
                await sql.ExecuteNonQueryAsync();
                await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await store.PreparePremiumCartAsync(account,before,cart.Character,cart.Assets,proof,catalog,catalog,null,default);});
                Check.True(LocalItemRules.SameAssets(before,await new MySqlStateStore(lease).ReadAssetsAsync(account,default)));
                sql.CommandText="DROP TRIGGER fail_mileage_checkout";await sql.ExecuteNonQueryAsync();
            }
            using var write=await store.PreparePremiumCartAsync(account,before,cart.Character,cart.Assets,proof,catalog,catalog,null,default);
            write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;
        }
        await Purchase(paid,true);Check.Equal(200,before.Mileage.Balance);
        var request=new LocalMileageItemCommand(2,source.Slot,0);
        var executor=new LocalMileageItemExecutor(store,store,new MileageItems(definition),new Towns(),new FoundationExecutor(),()=>now.ToUnixTimeMilliseconds());
        CommandContext Context(LocalMileageItemReplay? replay=null)=>new(owner,new(true,1,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),before)
            .SetItems(replay is null?[]:new[]{KeyValuePair.Create<Type,IModuleState>(typeof(LocalMileageItemReplay),replay)})));
        var effect=await executor.ExecuteAsync(request,Context(),default);using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var outcome=(LocalMileageItemOutcome)prepared.Success.Outcome!;Check.Equal(LocalMileageItemStatus.Used,outcome.Result);
            account=outcome.Account;before=outcome.Assets!;Check.Equal(800,before.Mileage.Balance);
            var duplicate=await executor.ExecuteAsync(request,Context(outcome.Replay),default);
            Check.Equal(LocalMileageItemStatus.Replay,((LocalMileageItemOutcome)duplicate.Outcome!).Result);Check.True(duplicate.Prepared is null);
        }
        var empty=await executor.ExecuteAsync(request with {Sequence=3},Context(),default);Check.Equal(LocalMileageItemStatus.Rejected,((LocalMileageItemOutcome)empty.Outcome!).Result);
        await Purchase(paid);Check.Equal(400,before.Mileage.Balance);
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[paid],now,catalog,catalog,null));
        await Purchase(new(820303,0,255,255));Check.Equal(400L,before.Cera);Check.Equal(new LocalMileageWallet(431,31,0),before.Mileage);
        var daily=new LocalCashBuySelection(820304,0,255,255){MileagePage=true};await Purchase(daily);
        Check.Equal(new LocalMileageWallet(431,31,0),before.Mileage);Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,before,[daily],now,catalog,catalog,null));
        var finalAccount=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner,account.Epoch,default);
        var final=await new MySqlStateStore(lease).ReadAssetsAsync(finalAccount,default);Check.True(LocalItemRules.SameAssets(before,final));
        Check.Equal(2u,final.CashPurchases[LocalMileagePurchaseRules.Counter(820301)].Count);
        // Preserve the pre-existing zero-CERA mixed cart: gold contract plus a
        // separately qualified weekly free box uses one complete checkout proof.
        sql.CommandText="UPDATE local_entry_characters SET level=100,gold=3000000 WHERE id=@character";sql.Parameters.AddWithValue("@character",account.Selected!.Id);await sql.ExecuteNonQueryAsync();sql.Parameters.Clear();
        account=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner,account.Epoch,default);before=await store.ReadAssetsAsync(account,default);
        ImmutableArray<LocalCashBuySelection> mixed=[new(LocalPremiumRules.Commodity,0,255,255),new(820305,0,255,255)];
        var mixedPlan=LocalCashCartRules.Plan(account,before,mixed,now,catalog,catalog,null);
        using(var write=await store.PreparePremiumCartAsync(account,before,mixedPlan.Character,mixedPlan.Assets,new(mixed,now){QualitySeeds=mixedPlan.QualitySeeds},catalog,catalog,null,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(1000000L,before.Gold);Check.Equal(1u,before.CashPurchases[310].Count);Check.True(before.Premium.ConquerorExpiresAt>now.ToUnixTimeSeconds());
    }
    private static async Task MigrationStorage()
    {
        await using(var empty=await MySqlTestDatabase.CreateAsync())
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>{_=await MySqlSchemaMigrations.PrepareAsync(empty.Factory,["foundation","local-entry"],default,expectedDatabaseId:Guid.NewGuid(),activeCloudOnly:true);});
            await using var emptyDb=await empty.Factory.OpenAsync(default);Check.Equal(0,(await MySqlSchemaValidator.ReadTablesAsync(emptyDb,default)).Count);
        }
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
        await using var db=await fixture.Factory.OpenAsync(default);using var sql=db.CreateCommand();
        sql.CommandText="INSERT INTO local_entry_accounts(account,phase,cera,asset_revision) VALUES('local',5,123456,7); UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";
        await sql.ExecuteNonQueryAsync();
        await using(var priorLease=await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default))
            await Check.ThrowsAsync<InvalidOperationException>(async()=>{_=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);});
        var stopped=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default);Check.True(stopped!.WriterConnection is not null);
        sql.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql+LocalGuildGrowthMySqlTests.RestoreOldMemoCheck+"""
            ALTER TABLE local_entry_accounts
                DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format,
                DROP CHECK local_entry_accounts_chk_24,DROP COLUMN guild_cargo_format,
                DROP CHECK local_entry_accounts_chk_23,DROP COLUMN guild_format,
                DROP CHECK local_entry_accounts_chk_13,DROP CHECK local_entry_accounts_chk_14,DROP CHECK local_entry_accounts_chk_15,
                DROP CHECK local_entry_accounts_chk_16,DROP CHECK local_entry_accounts_chk_17,DROP CHECK local_entry_accounts_chk_18,
                DROP CHECK local_entry_accounts_chk_19,DROP CHECK local_entry_accounts_chk_20,DROP CHECK local_entry_accounts_chk_21,DROP CHECK local_entry_accounts_chk_22,
                DROP COLUMN mileage,DROP COLUMN mileage_by_cashshop,DROP COLUMN today_mileage,DROP COLUMN summer2021_mask,DROP COLUMN summer2021_chance,DROP COLUMN summer2021_claimed,
                DROP COLUMN backgrounds_json,DROP COLUMN background_group,DROP COLUMN background_id
            """;
        await sql.ExecuteNonQueryAsync();
        // MySQL reparses the pre-existing regexp literal on ALTER. Recreate the
        // exact published V2 check, rather than testing a manually changed schema.
        sql.CommandText="ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_1, ADD CONSTRAINT local_entry_accounts_chk_1 "+MySqlSchemaDefinition.CloudAccountCheck;
        await sql.ExecuteNonQueryAsync();
        var old=MySqlSchemaDefinition.CloudAccountsV2.Single(table=>table.Name=="local_entry_accounts");
        await MySqlSchemaValidator.ValidateTableAsync(db,old,default);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{_=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,activeCloudOnly:true);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{_=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,expectedDatabaseId:Guid.NewGuid(),activeCloudOnly:true);});
        await MySqlSchemaValidator.ValidateTableAsync(db,old,default);
        sql.CommandText="UPDATE s9a1_storage_state SET phase='SchemaReady',write_admission_opened=0 WHERE singleton=1";await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{_=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,expectedDatabaseId:state.DatabaseId,activeCloudOnly:true);});
        await MySqlSchemaValidator.ValidateTableAsync(db,old,default);
        sql.CommandText="UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";await sql.ExecuteNonQueryAsync();
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,expectedDatabaseId:state.DatabaseId,activeCloudOnly:true);Check.Equal(state.DatabaseId,upgraded.DatabaseId);
        var again=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,expectedDatabaseId:state.DatabaseId,activeCloudOnly:true);Check.Equal(upgraded,again);
        sql.CommandText="SELECT cera,asset_revision,mileage,mileage_by_cashshop,today_mileage,summer2021_mask,summer2021_chance,summer2021_claimed,backgrounds_json,background_group,background_id FROM local_entry_accounts WHERE account='local'";
        await using var reader=await sql.ExecuteReaderAsync();Check.True(await reader.ReadAsync());Check.Equal(123456L,reader.GetInt64(0));Check.Equal(7L,reader.GetInt64(1));
        for(int i=2;i<8;i++)Check.Equal(0,Convert.ToInt32(reader.GetValue(i)));
        Check.Bytes("[]"u8.ToArray(),(byte[])reader.GetValue(8));Check.Equal((byte)0,reader.GetByte(9));Check.Equal((ushort)0,reader.GetUInt16(10));
        await using var nextWriter=await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default);Check.True(nextWriter.Generation>stopped.WriterGeneration);
    }
}
