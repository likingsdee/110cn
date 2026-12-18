using System.Collections.Immutable;
using System.Data;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic assets in an isolated MySQL schema.
internal static class SharedMaterialStorageTests
{
    private static LocalItemTemplate Crystal=>new(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
    private static LocalItemTemplate Soul=>new(10100115,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Shared material MySQL two characters restore one full UID and permanent grant receipt",SharedGrant);
        yield return("Shared material MySQL stale account revision and replaced owner cannot write",AccountFence);
        yield return("Shared material MySQL disposal SQL failure and stored core tampering roll back every fact",Rollback);
        yield return("Shared material MySQL bag/shared conversion retains UID core detail and rolls back",OwnerConversion);
        yield return("Shared material schema enforces exact native template slots quantity and opaque core",Constraints);
    }

    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,LocalAccountSnapshot account):IAsyncDisposable
    {
        public MySqlStateStore Store {get;}=store;
        public LocalAccountSnapshot Account {get;}=account;

        public static async Task<Fixture> Create(int characters=1)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var store=new MySqlStateStore(lease);
                await store.InitializeLocalEntryAsync(default);
                var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
                for(int i=0;i<characters;i++)
                    account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"Shared"+(char)('A'+i),
                        new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default));
                return new Fixture(database,lease,store,await Select(store,account,0));
            }
            catch
            {
                try{if(lease is not null)await lease.DisposeAsync();}
                finally{await database.DisposeAsync();}
                throw;
            }
        }

        public Task<MySqlConnection> Open()=>database.Factory.OpenAsync(default,dedicated:true);

        public async Task<MySqlStateStore> ColdStore()
        {
            await database.Factory.ClearPoolAsync();
            return new MySqlStateStore(lease);
        }

        public async Task<int> Sql(string sql)
        {
            await using var db=await Open();
            using var command=db.CreateCommand();command.CommandText=sql;
            return await command.ExecuteNonQueryAsync();
        }

        public async Task<long> Number(string sql)
        {
            await using var db=await Open();
            using var command=db.CreateCommand();command.CommandText=sql;
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        public async Task<string> Image()
        {
            await using var db=await Open();
            await using var snapshot=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,default);
            using var command=db.CreateCommand();command.Transaction=snapshot;
            command.CommandText="SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_TYPE='BASE TABLE' ORDER BY TABLE_NAME";
            var names=new List<string>();
            await using(var reader=await command.ExecuteReaderAsync())
                while(await reader.ReadAsync())names.Add(reader.GetString(0));
            var tables=new List<object>();
            foreach(string name in names)
            {
                string quoted="`"+name.Replace("`","``",StringComparison.Ordinal)+"`";
                tables.Add(new {Name=name,Definition=await Rows(command,"SHOW CREATE TABLE "+quoted),
                    Rows=await Rows(command,"SELECT * FROM "+quoted)});
            }
            var triggers=await Rows(command,"SHOW TRIGGERS");
            await snapshot.CommitAsync();
            return JsonSerializer.Serialize(new {Tables=tables,Triggers=triggers});
        }

        private static async Task<string[]> Rows(MySqlCommand command,string sql)
        {
            command.CommandText=sql;
            await using var reader=await command.ExecuteReaderAsync();
            var rows=new List<string>();
            while(await reader.ReadAsync())
                rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount)
                    .Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
            rows.Sort(StringComparer.Ordinal);
            return rows.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            try{await lease.DisposeAsync();}
            finally{await database.DisposeAsync();}
        }
    }

    private static async Task<LocalAccountSnapshot> Select(ILocalEntryStore store,LocalAccountSnapshot account,int index)
    {
        if(account.Selected is not null && account.Selected.Id!=account.Characters[index].Id)
        {
            using var roster=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            roster.Commit();account=roster.Proposed;
        }
        using var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[index]},false,default);
        write.Commit();return write.Proposed;
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Commit(ILocalAssetsStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
        write.Commit();return(write.ProposedAccount,write.ProposedAssets);
    }

    private static async Task AssertPhysicalAsset(Fixture fixture,LocalItemAsset row,ushort? characterId,string? savedKey=null)
    {
        byte[] uid=Encoding.ASCII.GetBytes(savedKey??row.InstanceId.ToString("N"));
        await using var db=await fixture.Open();
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT 'shared',account,NULL,instance_id,0,slot,count,template_json,attributes_json,raw119,detail
                FROM local_shared_material_assets WHERE instance_id=@uid
            UNION ALL
            SELECT 'character',account,character_id,instance_id,location,slot,count,template_json,attributes_json,raw119,detail
                FROM local_item_assets WHERE instance_id=@uid
            """;
        command.Parameters.AddWithValue("@uid",uid);
        await using(var reader=await command.ExecuteReaderAsync())
        {
            Check.True(await reader.ReadAsync(),"The owned physical asset row was not found");
            Check.Equal(characterId is null?"shared":"character",reader.GetString(0));
            Check.Bytes("local"u8.ToArray(),reader.GetFieldValue<byte[]>(1));
            Check.Equal(characterId,reader.IsDBNull(2)?null:reader.GetUInt16(2));
            Check.Bytes(uid,reader.GetFieldValue<byte[]>(3));
            Check.Equal(row.Location,reader.GetByte(4));
            Check.Equal(row.Slot,reader.GetUInt16(5));
            Check.Equal(row.Count,reader.GetUInt32(6));
            Check.Bytes(JsonSerializer.SerializeToUtf8Bytes(row.Template),reader.GetFieldValue<byte[]>(7));
            Check.Bytes(JsonSerializer.SerializeToUtf8Bytes(row.Attributes),reader.GetFieldValue<byte[]>(8));
            Check.Bytes(row.Raw119.ToArray(),reader.GetFieldValue<byte[]>(9));
            Check.Bytes(row.Detail.ToArray(),reader.GetFieldValue<byte[]>(10));
            Check.True(!await reader.ReadAsync(),"The UID appeared in more than one container");
        }
        command.CommandText="SELECT uid FROM local_asset_uid_registry WHERE uid=UNHEX(@uid)";
        Check.Bytes(row.InstanceId.ToByteArray(bigEndian:true),(byte[])(await command.ExecuteScalarAsync())!);
    }

    private static Task RejectPrepare<T>(ILocalAssetsStore store,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,Action<T> assert) where T:Exception
        =>Check.ThrowsAsync<T>(async()=>
        {
            try{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);}
            catch(T error){assert(error);throw;}
        });

    private static void AssertSignal(LocalEntryPersistenceException error,string message)
    {
        Check.Equal("AssetsPrepare",error.Phase);
        Check.True(error.InnerException is MySqlException);
        var signal=(MySqlException)error.InnerException!;
        Check.Equal(1644,signal.Number);Check.Equal("45000",signal.SqlState);Check.Equal(message,signal.Message);
    }

    private static void AssertStoredMismatch(InvalidDataException error)
        =>Check.Equal("Stored gameplay facts differ from the authorized complete mutation",error.Message);

    private static async Task SharedGrant()
    {
        await using var fixture=await Fixture.Create(2);
        var store=fixture.Store;var account=fixture.Account;var before=await store.ReadAssetsAsync(account,default);
        var receipt=new LocalRewardReceipt("shared:test:reward","one-source","frozen-crystal-and-soul");
        var plan=LocalAssetMutations.PlanChange(account,before,[],[new(Crystal,12,new(0,0)),new(Soul,7,new(0,0))],new(Gold:5),receipt);
        Check.True(plan.Items.All(r=>r.InstanceId==Guid.Empty));var committed=await Commit(store,account,before,plan);account=committed.Account;
        Check.Equal(1L,account.AssetRevision);Check.Equal(1L,committed.Assets.AccountRevision);
        Check.Equal(2L,await fixture.Number("SELECT COUNT(*) FROM local_shared_material_assets WHERE account='local'"));
        Check.Equal(0L,await fixture.Number("SELECT COUNT(*) FROM local_item_assets"));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{3033,10100115}));
        var crystal=committed.Assets.Items.Single(r=>r.Template.TemplateId==3033);var soul=committed.Assets.Items.Single(r=>r.Template.TemplateId==10100115);
        Check.Equal((ushort)363,crystal.Slot);Check.Equal((ushort)369,soul.Slot);Check.True(crystal.InstanceId!=Guid.Empty && soul.InstanceId!=Guid.Empty);
        await AssertPhysicalAsset(fixture,crystal,null);
        await AssertPhysicalAsset(fixture,soul,null);
        var saved=committed.Assets.Receipts[receipt.Key];Check.Equal(2,saved.Grants.Length);Check.Equal(1L,saved.Revision);
        Check.True(saved.Grants.Any(g=>g.InstanceId==crystal.InstanceId && g.Location==0 && g.Slot==363 && g.Granted==12));
        Check.True(ReferenceEquals(committed.Assets,LocalAssetMutations.PlanChange(account,committed.Assets,[],[new(Crystal,12,new(0,0))],new(Gold:5),receipt)));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(store,account,1);
        var cold=await fixture.ColdStore();var second=await cold.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.Same(crystal,second.Items.Single(r=>r.Template.TemplateId==3033)));
        Check.True(LocalItemRules.Same(soul,second.Items.Single(r=>r.Template.TemplateId==10100115)));
        Check.Equal(1L,second.AccountRevision);Check.Equal(0L,second.Gold);Check.True(second.Receipts.IsEmpty);
        var spent=await Commit(store,account,second,LocalAssetMutations.Consume(account,second,new LocalAssetDebit(crystal.InstanceId,3,crystal)));
        account=await Select(store,spent.Account,0);
        cold=await fixture.ColdStore();var first=await cold.ReadAssetsAsync(account,default);
        Check.Equal(9u,first.Items.Single(r=>r.InstanceId==crystal.InstanceId).Count);Check.Equal(2L,account.AssetRevision);
        Check.True(LocalItemRules.SameReceipt(saved,first.Receipts[receipt.Key]));
        await AssertPhysicalAsset(fixture,crystal with {Count=9},null);
        string image=await fixture.Image();await cold.InitializeLocalEntryAsync(default);Check.Equal(image,await fixture.Image());
    }
    private static async Task AccountFence()
    {
        await using var fixture=await Fixture.Create();
        var store=fixture.Store;var account=fixture.Account;var before=await store.ReadAssetsAsync(account,default);
        var plan=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Crystal,3,new(0,0)));var first=await Commit(store,account,before,plan);
        string committed=await fixture.Image();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});
        Check.Equal(committed,await fixture.Image());
        account=first.Account;before=first.Assets;
        Check.Equal(1,await fixture.Sql("UPDATE local_entry_accounts SET asset_revision=asset_revision+1"));
        string changed=await fixture.Image();var next=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Soul,1,new(0,0)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.Equal(changed,await fixture.Image());
        var staleOwner=account;using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(store,account,0);changed=await fixture.Image();
        var cold=await fixture.ColdStore();
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>cold.ReadAssetsAsync(staleOwner,default));Check.Equal(changed,await fixture.Image());
    }
    private static async Task Rollback()
    {
        await using var fixture=await Fixture.Create();
        var store=fixture.Store;var account=fixture.Account;var before=await store.ReadAssetsAsync(account,default);
        var plan=LocalAssetMutations.PlanChange(account,before,[],[new(Crystal,8,new(0,0))],new(Gold:17),new("atomic:shared","source","result"));
        string original=await fixture.Image();using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default))
            Check.True(abandoned.ProposedAssets.Items.Single().InstanceId!=Guid.Empty);
        Check.Equal(original,await fixture.Image());
        await fixture.Sql("""
            CREATE TRIGGER reject_shared BEFORE INSERT ON local_shared_material_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='shared insert fault'
            """);
        try
        {
            string faulted=await fixture.Image();
            await RejectPrepare<LocalEntryPersistenceException>(store,account,before,plan,error=>AssertSignal(error,"shared insert fault"));
            Check.Equal(faulted,await fixture.Image());
        }
        finally{await fixture.Sql("DROP TRIGGER reject_shared");}
        await fixture.Sql("""
            CREATE TRIGGER alter_shared BEFORE INSERT ON local_shared_material_assets FOR EACH ROW
            SET NEW.detail=X'41'
            """);
        try
        {
            string faulted=await fixture.Image();
            await RejectPrepare<InvalidDataException>(store,account,before,plan,AssertStoredMismatch);
            Check.Equal(faulted,await fixture.Image());
        }
        finally{await fixture.Sql("DROP TRIGGER alter_shared");}
        Check.Equal(original,await fixture.Image());
        var committed=await Commit(store,account,before,plan);account=committed.Account;before=committed.Assets;
        await fixture.Sql("""
            CREATE TRIGGER alter_shared_update BEFORE UPDATE ON local_shared_material_assets FOR EACH ROW
            SET NEW.count=NEW.count+1
            """);
        plan=LocalAssetMutations.Consume(account,before,new LocalAssetDebit(before.Items.Single().InstanceId,1,before.Items.Single()));
        try
        {
            string faulted=await fixture.Image();
            await RejectPrepare<InvalidDataException>(store,account,before,plan,AssertStoredMismatch);
            Check.Equal(faulted,await fixture.Image());
        }
        finally{await fixture.Sql("DROP TRIGGER alter_shared_update");}
        var retry=await Commit(store,account,before,plan);
        var cold=await fixture.ColdStore();
        Check.True(LocalItemRules.SameAssets(retry.Assets,await cold.ReadAssetsAsync(retry.Account,default)));
    }
    private static async Task OwnerConversion()
    {
        await using var fixture=await Fixture.Create();
        var store=fixture.Store;var account=fixture.Account;var before=await store.ReadAssetsAsync(account,default);
        var row=new LocalItemAsset(Guid.Empty,Crystal,4,0,121,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        // Model a legacy character row with a case-preserved UID and opaque bytes.
        var legacy=await Commit(store,account,before,before with {Items=[row]});account=legacy.Account;before=legacy.Assets;row=before.Items.Single();
        string legacyKey=row.InstanceId.ToString("N").ToUpperInvariant();
        byte[] raw=new byte[119];raw[50]=0xA5;raw[118]=0x5A;
        byte[] detail=[0x00,0x80,0xFF];
        await using(var db=await fixture.Open())
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="UPDATE local_item_assets SET instance_id=@legacyUid,raw119=@raw,detail=@detail WHERE instance_id=@allocatedUid";
            seed.Parameters.AddWithValue("@legacyUid",Encoding.ASCII.GetBytes(legacyKey));
            seed.Parameters.AddWithValue("@allocatedUid",Encoding.ASCII.GetBytes(row.InstanceId.ToString("N")));
            seed.Parameters.AddWithValue("@raw",raw);
            seed.Parameters.AddWithValue("@detail",detail);
            Check.Equal(1,await seed.ExecuteNonQueryAsync());
        }
        var cold=await fixture.ColdStore();before=await cold.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.Same(row with {Raw119=raw.ToImmutableArray(),Detail=detail.ToImmutableArray()},before.Items.Single()));
        row=before.Items.Single();await AssertPhysicalAsset(fixture,row,account.Selected!.Id,legacyKey);
        var plan=before with {Items=[row with {Slot=363}]};string original=await fixture.Image();
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default))Check.Equal(row.InstanceId,abandoned.ProposedAssets.Items.Single().InstanceId);
        Check.Equal(original,await fixture.Image());
        await fixture.Sql("""
            CREATE TRIGGER reject_shared_conversion BEFORE INSERT ON local_shared_material_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='conversion failure'
            """);
        try
        {
            string faulted=await fixture.Image();
            await RejectPrepare<LocalEntryPersistenceException>(store,account,before,plan,error=>AssertSignal(error,"conversion failure"));
            Check.Equal(faulted,await fixture.Image());
        }
        finally{await fixture.Sql("DROP TRIGGER reject_shared_conversion");}
        var shared=await Commit(store,account,before,plan);Check.True(LocalItemRules.Same(row with {Slot=363},shared.Assets.Items.Single()));
        Check.Equal(0L,await fixture.Number("SELECT COUNT(*) FROM local_item_assets"));
        Check.Equal(1L,await fixture.Number("SELECT COUNT(*) FROM local_shared_material_assets"));
        await AssertPhysicalAsset(fixture,row with {Slot=363},null,legacyKey);
        account=shared.Account;before=shared.Assets;plan=before with {Items=[before.Items.Single() with {Location=2,Slot=0}]};
        var restored=await Commit(store,account,before,plan);Check.True(LocalItemRules.Same(row with {Location=2,Slot=0},restored.Assets.Items.Single()));
        Check.Equal(1L,await fixture.Number("SELECT COUNT(*) FROM local_item_assets"));
        Check.Equal(0L,await fixture.Number("SELECT COUNT(*) FROM local_shared_material_assets"));
        await AssertPhysicalAsset(fixture,row with {Location=2,Slot=0},restored.Account.Selected!.Id,legacyKey);
        cold=await fixture.ColdStore();
        Check.True(LocalItemRules.Same(row with {Location=2,Slot=0},(await cold.ReadAssetsAsync(restored.Account,default)).Items.Single()));
    }
    private static async Task Constraints()
    {
        await using var fixture=await Fixture.Create();
        var store=fixture.Store;var account=fixture.Account;var before=await store.ReadAssetsAsync(account,default);
        var committed=await Commit(store,account,before,LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Crystal,1,new(0,0))));
        string original=await fixture.Image();
        foreach(var (assignment,errorNumber) in new (string,int)[]{
            ("slot=364",3819),("count=0",3819),("count=4294967296",3819),
            ("raw119=REPEAT(X'00',118)",3819),("detail=REPEAT(X'80',65537)",3819),("template_json='{}'",3819),
            ("account='missing'",1452),("instance_id='00000000000000000000000000000000'",3819)})
        {
            await Check.ThrowsAsync<MySqlException>(async()=>
            {
                try{await fixture.Sql("UPDATE local_shared_material_assets SET "+assignment);}
                catch(MySqlException error){Check.Equal(errorNumber,error.Number);throw;}
            });
            Check.Equal(original,await fixture.Image());
        }
        // MySQL coerces the SQL text expression to bytes in the BLOB column.
        await using(var db=await fixture.Open())
        await using(var transaction=await db.BeginTransactionAsync())
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;
            command.CommandText="UPDATE local_shared_material_assets SET detail='not a blob'";
            Check.Equal(1,await command.ExecuteNonQueryAsync());
            command.CommandText="SELECT detail FROM local_shared_material_assets";
            var value=await command.ExecuteScalarAsync();
            Check.True(value is byte[]);
            Check.Bytes("not a blob"u8.ToArray(),(byte[])value!);
            await transaction.RollbackAsync();
        }
        Check.Equal(original,await fixture.Image());
        Check.Equal(1,await fixture.Sql("UPDATE local_shared_material_assets SET count=4294967295"));
        Check.Equal((long)uint.MaxValue,await fixture.Number("SELECT count FROM local_shared_material_assets"));
        var cold=await fixture.ColdStore();
        var capped=(await cold.ReadAssetsAsync(committed.Account,default)).Items.Single();
        Check.Equal(uint.MaxValue,capped.Count);
        await AssertPhysicalAsset(fixture,capped,null);
        Check.Equal(1,await fixture.Sql("""
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                SELECT account,(SELECT selected_id FROM local_entry_accounts WHERE account='local'),instance_id,template_json,1,0,121,attributes_json,raw119,detail
                FROM local_shared_material_assets;
            """));
        string duplicate=await fixture.Image();
        await Check.ThrowsAsync<InvalidDataException>(()=>cold.ReadLocalEntryAsync(committed.Account.OwnerGuid,committed.Account.Epoch,default));
        Check.Equal(duplicate,await fixture.Image());
    }
}
