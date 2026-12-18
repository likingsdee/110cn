using System.Collections.Immutable;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task CargoDragRules()
    {
        var account=CargoRuleAccount();
        await CargoQuickSlotRules(account);
        var template=Stack with {FirstBagSlot=65,LastBagSlot=120,StackLimit=10};
        LocalItemAsset Item(byte list,ushort slot,uint count)=>new(Guid.NewGuid(),template,count,list,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        foreach(var (from,to) in new (byte,byte)[]{(0,2),(2,0),(0,12),(12,0),(2,12),(12,2)})
        {
            ushort first=to==0?(ushort)65:(ushort)2,empty=to==0?(ushort)66:(ushort)3,other=to==0?(ushort)67:(ushort)4;
            var source=Item(from,from==0?(ushort)68:(ushort)0,8);
            var existing=Item(to,first,8);var second=Item(to,other,9);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source,existing,second],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var request=Move(source,to,empty,8);
            var plan=LocalAssetsRules.Plan(account,before,request);
            Assert(plan.Result.DestinationSlot==first&&plan.Result.Count==2,"ACK must name actual first merged slot and delta");
            Assert(plan.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count==10&&plan.Next.Items.Single(x=>x.InstanceId==second.InstanceId).Count==10,"Cross drag failed to fill existing stacks first");
            var spill=plan.Next.Items.Single(x=>x.Slot==empty&&x.Location==to);
            Assert(spill.Count==5&&spill.InstanceId==source.InstanceId,"Full source transfer did not retain UID for remainder");
            Assert(LocalItemRules.SameQuantities(before,plan.Next),"Cross drag lost or duplicated frozen inventory");
            var small=before with {Items=[source with {Count=1},existing]};
            var simple=LocalAssetsRules.Plan(account,small,request with {Count=1});
            Assert(simple.Next.Items.Length==1&&simple.Next.Items[0].InstanceId==existing.InstanceId&&simple.Next.Items[0].Count==9,"Explicit empty drag created a duplicate stack");
            var bound=before with {Items=[source,existing with {Attributes=existing.Attributes with {Binding=1}}]};
            var separated=LocalAssetsRules.Plan(account,bound,request);
            Assert(separated.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count==8&&separated.Next.Items.Single(x=>x.Slot==empty&&x.Location==to).Count==8,"Different binding was merged");
            var opaque=before with {Items=[source,existing with {Raw119=existing.Raw119.SetItem(50,1)}]};
            Assert(LocalAssetsRules.Plan(account,opaque,request).Next.Items.Length==2,"Different opaque core was merged");
            var timed=before with {Items=[source,existing with {Attributes=existing.Attributes with {ExpiresAt=DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()}}]};
            Assert(LocalAssetsRules.Plan(account,timed,request).Next.Items.Length==2,"Different expiry was merged");
        }
        foreach(byte list in new byte[]{0,2,12})
        {
            ushort sourceSlot=list==0?(ushort)65:(ushort)2,empty=list==0?(ushort)66:(ushort)3;
            var source=Item(list,sourceSlot,8);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var split=LocalAssetsRules.Plan(account,before,Move(source,list,empty,3));
            Assert(split.Next.Items.Length==2&&split.Next.Items.Single(x=>x.InstanceId==source.InstanceId).Count==5,"Same-container explicit split was collapsed");
        }
        // Full vault still accepts a transfer spread over two compatible stacks;
        // one extra item must fail atomically without publishing the partial fills.
        var fullSource=Item(0,65,4);var a=Item(12,0,8);var b=Item(12,1,8);
        var full=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
            {Items=[fullSource,a,b],AccountCargoCapacity=2};
        var filled=LocalAssetsRules.Plan(account,full,Move(fullSource,12,ushort.MaxValue,4));
        Assert(filled.Next.Items.Length==2&&filled.Next.Items.All(x=>x.Count==10),"Full vault ignored aggregate compatible capacity");
        var overflow=full with {Items=[fullSource with {Count=5},a,b]};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,overflow,Move(overflow.Items[0],12,ushort.MaxValue,5))));
        Assert(overflow.Items[1].Count==8&&overflow.Items[2].Count==8,"Rejected overflow changed original snapshot");
    }

    private static async Task CargoDragPersistence()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var db=await database.Factory.OpenAsync(default);
        LocalAccountSnapshot previousOwner;
        LocalAssetsSnapshot committed;
        Guid databaseId;
        long generation;
        await using(var lease=await MySqlLocalEntryTests.Activate(database))
        {
            var (store,account)=await NewMySql(lease);
            var before=await store.ReadAssetsAsync(account,default);
            var seed=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,18,new(0,0))));
            account=seed.Account;before=seed.Assets;var source=before.Items.Single();
            using(var first=await store.PrepareAssetsAsync(account,before,LocalAssetsRules.Plan(account,before,Move(source,2,2,5)).Next,default))
            {first.Commit();account=first.ProposedAccount;before=first.ProposedAssets;}
            source=before.Items.Single(x=>x.Location==0);var cargo=before.Items.Single(x=>x.Location==2);
            var plan=LocalAssetsRules.Plan(account,before,Move(source,2,3,7));
            Check.Equal((ushort)2,plan.Result.DestinationSlot);
            Check.Equal(12u,plan.Next.Items.Single(x=>x.Location==2).Count);
            await AssertCargoRows(db,before);
            await RejectCargoWrite(db,store,account,before,plan.Next);
            using(var drop=db.CreateCommand())
            {
                drop.CommandText="DROP TRIGGER reject_cargo_write";
                await drop.ExecuteNonQueryAsync();
            }
            using(var write=await store.PrepareAssetsAsync(account,before,plan.Next,default))
            {write.Commit();previousOwner=write.ProposedAccount;committed=write.ProposedAssets;}
            var bag=committed.Items.Single(x=>x.Location==0);
            var merged=committed.Items.Single(x=>x.Location==2);
            Check.Equal(source.InstanceId,bag.InstanceId);
            Check.Equal(source.Slot,bag.Slot);
            Check.Equal(6u,bag.Count);
            Check.Equal(cargo.InstanceId,merged.InstanceId);
            Check.Equal(cargo.Slot,merged.Slot);
            Check.Equal(12u,merged.Count);
            await AssertCargoRows(db,committed);
            var state=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!;
            databaseId=state.DatabaseId;
            generation=lease.Generation;
            Check.Equal(generation,state.WriterGeneration);
        }

        await using var restarted=await MySqlWriteLease.AcquireAsync(database.Factory,databaseId,default,expectedGeneration:generation);
        Check.Equal(generation+1,restarted.Generation);
        var cold=new MySqlStateStore(restarted);
        var owner=MySqlLocalEntryTests.Commit(await cold.PrepareLoginAsync(Guid.NewGuid(),default));
        owner=MySqlLocalEntryTests.Commit(await cold.PrepareSaveAsync(owner,
            owner with {Phase=LocalEntryPhase.TownReady,Selected=owner.Characters.Single()},false,default));
        Check.Equal(committed.CharacterId,owner.Selected!.Id);
        Check.Equal(committed.Revision,owner.Selected.Revision);
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner,default)),"Cold writer changed committed cargo facts");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await cold.ReadAssetsAsync(previousOwner,default));
        await AssertCargoRows(db,committed);
    }

    private static LocalAccountSnapshot CargoRuleAccount()
    {
        var selected=new LocalCharacter(1,0,"Cargo",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),
            1,0,0,0,0,0,new string('A',64));
        return new(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
    }

    private static async Task RejectCargoWrite(MySqlConnection db,MySqlStateStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        using var arm=db.CreateCommand();
        arm.CommandText="""
            CREATE TRIGGER reject_cargo_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='fixture cargo write fault'
            """;
        await arm.ExecuteNonQueryAsync();
        bool rejected=false;
        try
        {
            using var write=await store.PrepareAssetsAsync(account,before,next,default);
            write.Commit();
        }
        catch(LocalEntryPersistenceException failure) when(failure.InnerException is MySqlException sql)
        {
            Check.Equal("AssetsPrepare",failure.Phase);
            Check.Equal(1644,sql.Number);
            Check.Equal("fixture cargo write fault",sql.Message);
            rejected=true;
        }
        Check.True(rejected,"Cargo write did not reach its native character UPDATE fault");
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Failed cargo write changed durable assets");
        Check.Equal(before.Revision,(await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Revision);
        await AssertCargoRows(db,before);
    }

    private static async Task AssertCargoRows(MySqlConnection db,LocalAssetsSnapshot expected)
    {
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT instance_id,character_id,location,slot,`count`,raw119,detail
            FROM local_item_assets WHERE account='local' ORDER BY location,slot
            """;
        await using var rows=await command.ExecuteReaderAsync();
        foreach(var item in expected.Items.OrderBy(x=>x.Location).ThenBy(x=>x.Slot))
        {
            Check.True(await rows.ReadAsync(),"Durable cargo row missing");
            Check.Bytes(Encoding.ASCII.GetBytes(item.InstanceId.ToString("N")),rows.GetFieldValue<byte[]>(0));
            Check.Equal((long)expected.CharacterId,rows.GetInt64(1));
            Check.Equal((long)item.Location,rows.GetInt64(2));
            Check.Equal((long)item.Slot,rows.GetInt64(3));
            Check.Equal((long)item.Count,rows.GetInt64(4));
            Check.Bytes(item.Raw119.ToArray(),rows.GetFieldValue<byte[]>(5));
            Check.Bytes(item.Detail.ToArray(),rows.GetFieldValue<byte[]>(6));
        }
        Check.True(!await rows.ReadAsync(),"Unexpected durable cargo row");
    }
}
