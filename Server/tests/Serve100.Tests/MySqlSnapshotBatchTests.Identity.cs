using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    private static async Task IdentityHistorySourceOrder()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await FateExchangeStorageTests.MySqlFixture.Create();
        await fixture.Save(fixture.Plan(490023506,new(2026,10,14,7,0,0,TimeSpan.FromHours(8))));
        Guid uid=fixture.Assets.Exchange.Latest.Single().Receipt.Grants.Single().InstanceId;
        var item=fixture.Assets.Items.Single(row=>row.InstanceId==uid).Template;
        await using var db=await fixture.Open();
        await SeedInvalidForeignProfile(db,token);
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                UPDATE local_entry_characters SET gameplay_json='{}' WHERE id=65000;
                DELETE FROM local_item_assets WHERE instance_id=@uid;
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES('cloud:1',65000,@uid,@template,1,0,65,'{}',@raw,X'');
                INSERT INTO local_weapon_assets(account,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,detail)
                    VALUES('cloud:1',65000,@upper,900001,123,40,50,1,1,REPEAT('B',64),0,9,@raw,X'')
                """;
            seed.Parameters.AddWithValue("@uid",Encoding.ASCII.GetBytes(uid.ToString("N")));
            seed.Parameters.AddWithValue("@upper",Encoding.ASCII.GetBytes(uid.ToString("N").ToUpperInvariant()));
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(item));seed.Parameters.AddWithValue("@raw",new byte[119]);
            await seed.ExecuteNonQueryAsync(token);
        }
        var owner=fixture.Account;
        await Check.ThrowsAsync<InvalidDataException>(()=>fixture.Store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));
        using(var repair=db.CreateCommand())
        {repair.CommandText="DELETE FROM local_weapon_assets WHERE character_id=65000";await repair.ExecuteNonQueryAsync(token);}
        var repaired=await fixture.Store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);
        Check.Equal(1L,repaired.Exchange.Total);
    }

    private static async Task IdentityLookupUpgrade()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        Guid databaseId;
        await using(var lease=await MySqlLocalEntryTests.Activate(fixture))
        {
            var store=new MySqlStateStore(lease);var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
            account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"IdentityUpgrade",
                new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),100,token));
        }
        await using var db=await fixture.Factory.OpenAsync(token);
        databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!.DatabaseId;
        var guards=new List<(string Name,string Event,string Table,string Statement)>();
        using(var query=db.CreateCommand())
        {
            query.CommandText="SELECT TRIGGER_NAME,EVENT_MANIPULATION,EVENT_OBJECT_TABLE,ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND LEFT(TRIGGER_NAME,20)='next_asset_identity_'";
            await using var rows=await query.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))guards.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetString(3)));
        }
        Check.Equal(18,guards.Count);
        foreach(var guard in guards)await MySqlCounterTests.ExecuteAsync(fixture.Factory,$"DROP TRIGGER `{guard.Name}`",token);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"""
            DROP TABLE local_asset_identity_lookup;
            UPDATE s9a1_storage_state SET format_version=5 WHERE singleton=1;
            INSERT INTO local_asset_uid_registry(uid) VALUES(UNHEX('11111111111111111111111111111111'));
            UPDATE local_entry_characters SET gameplay_json='{"UnknownReference":{"InstanceId":"00000000-0000-0000-0000-000000000000"}}'
            """,token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,"foundation,local-entry",token));
        var first=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,databaseId,activeCloudOnly:true);
        Check.Equal(databaseId,first.DatabaseId);
        Check.Equal(first,await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,databaseId,activeCloudOnly:true));
        using(var query=db.CreateCommand())
        {
            query.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=UNHEX('11111111111111111111111111111111')";
            Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
            query.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=UNHEX(REPEAT('0',32))";
            Check.Equal(0L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
            query.CommandText="SELECT COUNT(*) FROM local_asset_identity_lookup WHERE token=UNHEX(REPEAT('0',32))";
            Check.Equal(1L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        }
        var missing=guards.Single(g=>g.Name=="next_asset_identity_5_update");
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,$"DROP TRIGGER `{missing.Name}`",token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,databaseId,activeCloudOnly:true));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,$"CREATE TRIGGER `{missing.Name}` AFTER {missing.Event} ON `{missing.Table}` FOR EACH ROW {missing.Statement}",token);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"CREATE TRIGGER unknown_fate_trigger AFTER INSERT ON local_fate_exchange_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unknown synthetic trigger'",token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,"foundation,local-entry",token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"DROP TRIGGER unknown_fate_trigger; DROP TABLE local_asset_identity_lookup",token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,databaseId,activeCloudOnly:true));
    }

    private static async Task ScopedIdentityLookup()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"IdentityOwner",
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),100,token));
        await using var db=await fixture.Factory.OpenAsync(token);
        await SeedInvalidForeignProfile(db,token);
        // An unrelated malformed aggregate belongs to a full audit. A normal
        // owner's read must neither download it nor silently trust an old cache.
        var (current,commands)=await TraceSnapshot(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        Check.Equal(account.Selected?.Id,current.Selected?.Id);
        Check.True(commands.Any(sql=>sql.Contains("local_asset_identity_lookup",StringComparison.Ordinal)));
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);
        await Check.ThrowsAsync<InvalidDataException>(()=>ReadGlobal(store,db,tx,current,token));
        await tx.RollbackAsync(token);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_characters SET gameplay_json='{}' WHERE id=65000",token);
        var item=new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new string('B',64));
        var uid=Guid.ParseExact("aBcDeF1200112233445566778899aAbB","N");
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES('local',@id,@uid,@template,1,0,65,'{}',@raw,X'')
                """;
            seed.Parameters.AddWithValue("@id",account.Characters[0].Id);
            seed.Parameters.AddWithValue("@uid",Encoding.ASCII.GetBytes("aBcDeF1200112233445566778899aAbB"));
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(item));
            seed.Parameters.AddWithValue("@raw",new byte[119]);await seed.ExecuteNonQueryAsync(token);
        }
        var emptyRows=await ScopedIdentityRows(db,account.Account,token);
        Check.True(emptyRows.SequenceEqual(new[]{1,0,0}));
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                SELECT 'cloud:1',65000,LOWER(REPLACE(UUID(),'-','')),@template,1,0,j.slot,'{}',@raw,X''
                FROM JSON_TABLE(@slots,'$[*]' COLUMNS(slot int PATH '$')) j
                """;
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(item));
            seed.Parameters.AddWithValue("@raw",new byte[119]);
            seed.Parameters.AddWithValue("@slots",JsonSerializer.Serialize(Enumerable.Range(0,2048)));
            Check.Equal(2048,await seed.ExecuteNonQueryAsync(token));
        }
        var fullRows=await ScopedIdentityRows(db,account.Account,token);
        Check.True(fullRows.SequenceEqual(emptyRows));
        Console.WriteLine($"Identity related rows unrelated=0 [{string.Join(',',emptyRows)}]; unrelated=2048 [{string.Join(',',fullRows)}]");
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                INSERT INTO local_weapon_assets(account,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,detail)
                VALUES('cloud:1',65000,@uid,900001,123,40,50,1,1,REPEAT('B',64),0,9,@raw,X'')
                """;
            seed.Parameters.AddWithValue("@uid",Encoding.ASCII.GetBytes(uid.ToString("N").ToUpperInvariant()));
            seed.Parameters.AddWithValue("@raw",new byte[119]);
            try{await seed.ExecuteNonQueryAsync(token);}catch(Exception error){Console.WriteLine("Identity seed failed: "+error);throw;}
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        Console.WriteLine("Identity mixed-case cross-container duplicate rejected");
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"DELETE FROM local_weapon_assets WHERE character_id=65000",token);
        var mailAsset=new LocalItemAsset(uid,item,1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var mailbox=LocalMailboxState.Empty with {Mails=[new(1,"identity-mail","fingerprint","sender","title","body",0,100,[new(1,mailAsset)])]};
        await PutProfile(db,65000,LocalGameplayProfile.Empty with {Mailbox=mailbox},token);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        await PutProfile(db,65000,LocalGameplayProfile.Empty,token);
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar);
        avatar=avatar with {Avatar=avatar.Avatar! with {DetailId=uid}};
        await PutProfile(db,65000,LocalGameplayProfile.Empty with {SpecialAssets=new([avatar])},token);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet);
        await PutProfile(db,account.Characters[0].Id,LocalGameplayProfile.Empty with {SpecialAssets=new([pet])},token);
        var secondPet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet);
        Check.Equal(pet.Pet!.NativeSerial,secondPet.Pet!.NativeSerial);
        await PutProfile(db,65000,LocalGameplayProfile.Empty with {SpecialAssets=new([secondPet])},token);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        await PutProfile(db,65000,LocalGameplayProfile.Empty,token);
        await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        // Ordinary progression must not delete/reinsert identity rows. Failure
        // triggers make accidental index write amplification an observable error.
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"""
            CREATE TRIGGER fail_identity_insert BEFORE INSERT ON local_asset_identity_lookup FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unexpected identity insert';
            CREATE TRIGGER fail_identity_delete BEFORE DELETE ON local_asset_identity_lookup FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unexpected identity delete'
            """,token);
        await PutProfile(db,account.Characters[0].Id,LocalGameplayProfile.Empty with {SpecialAssets=new([pet]),ClassReplacementCount=1},token);
        Console.WriteLine("Identity progression update lookup inserts=0 deletes=0 (failure guards remained armed)");
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"DROP TRIGGER fail_identity_insert; DROP TRIGGER fail_identity_delete",token);
        using(var row=db.CreateCommand())
        {
            row.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=@uid";
            row.Parameters.AddWithValue("@uid",uid.ToByteArray(bigEndian:true));
            Check.Equal(1L,Convert.ToInt64(await row.ExecuteScalarAsync(token)));
        }
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"DELETE FROM local_item_assets WHERE account='local'",token);
        using(var row=db.CreateCommand())
        {
            row.CommandText="SELECT COUNT(*) FROM local_asset_uid_registry WHERE uid=@uid";
            row.Parameters.AddWithValue("@uid",uid.ToByteArray(bigEndian:true));
            Check.Equal(1L,Convert.ToInt64(await row.ExecuteScalarAsync(token)));
        }
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,token));
        var assets=await store.ReadAssetsAsync(account,token);
        var grant=LocalAssetsRules.PlanChange(account,assets,[],[new(item,1,new(0,0))],new());
        var (prepared,writeCommands)=await TraceSnapshot(()=>store.PrepareGameplayChangeAsync(account,assets,account.Selected!,grant,token).AsTask());
        using(prepared){prepared.Commit();account=prepared.ProposedAccount;assets=prepared.ProposedAssets;}
        var checks=writeCommands.Where(sql=>sql.Contains("WITH wanted AS",StringComparison.Ordinal)).ToArray();
        Check.Equal(1,checks.Length);Check.True(checks[0].Contains("JSON_TABLE(@identityScope",StringComparison.Ordinal));
        Check.True(!checks[0].Contains("own.account",StringComparison.Ordinal));
        var wallet=LocalAssetsRules.PlanChange(account,assets,[],[],new(Gold:1));
        var (walletWrite,walletCommands)=await TraceSnapshot(()=>store.PrepareGameplayChangeAsync(account,assets,account.Selected!,wallet,token).AsTask());
        using(walletWrite){walletWrite.Commit();}
        Check.True(!walletCommands.Any(sql=>sql.Contains("WITH wanted AS",StringComparison.Ordinal)));
        Console.WriteLine("Identity write grants=1 candidate; wallet-only=0 identity queries; unrelated inventory=2048");
    }

    private static async Task PutProfile(MySqlConnection db,ushort id,LocalGameplayProfile profile,CancellationToken token)
    {
        using var update=db.CreateCommand();update.CommandText="UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id";
        update.Parameters.AddWithValue("@json",JsonSerializer.SerializeToUtf8Bytes(profile));update.Parameters.AddWithValue("@id",id);
        Check.Equal(1,await update.ExecuteNonQueryAsync(token));
    }

    private static async Task<int[]> ScopedIdentityRows(MySqlConnection db,string account,CancellationToken token)
    {
        using var query=db.CreateCommand();query.CommandText=(string)typeof(MySqlStateStore)
            .GetField("ScopedAssetIdentitySql",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        query.Parameters.AddWithValue("@account",account);
        await using var rows=await query.ExecuteReaderAsync(token);var counts=new int[3];
        Check.Equal(5,rows.FieldCount);
        while(await rows.ReadAsync(token)) counts[rows.GetInt32(4)]++;
        Check.True(!await rows.NextResultAsync(token));
        return counts;
    }
}
