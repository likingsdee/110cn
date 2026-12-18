using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task GoldenBooksMySql()
    {
        await using var f=await LocalGmGameTests.NewMySql();
        var book=new LocalItemTemplate(490016534,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64));
        var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(book,3,new(0,0))],new(),preferQuickSlots:false);
        await f.Save(f.Account.Selected!,seed);
        var stack=f.Assets.Items.Single(row=>row.Template.TemplateId==book.TemplateId);
        // Make two separate rows using the same native bag operation available to players.
        var move=new LocalAssetMove(5,0,stack.Slot,book.TemplateId,1,0,90,0,0,uint.MaxValue,0,0);
        var (split,_)=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,move);
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,split,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var current=await f.ReadColdAssets(f.Account);
        Check.Equal(2,current.Items.Count(row=>row.Template.TemplateId==book.TemplateId));
        var sorted=LocalInventorySortRules.Plan(f.Account,current,new(2,0));
        using(var unused=await f.AssetsStore.PrepareAssetsAsync(f.Account,current,sorted,default)){}
        await f.ColdUnchanged(current);
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,current,sorted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ColdUnchanged(f.Assets);
        var saved=f.Assets.Items.Single(row=>row.Template.TemplateId==book.TemplateId);
        Check.Equal(stack.InstanceId,saved.InstanceId);Check.Equal(3U,saved.Count);
        Check.True(ReferenceEquals(f.Assets,LocalInventorySortRules.Plan(f.Account,f.Assets,new(2,0))));
    }

    private static async Task CargoSortTcp(byte list)
    {
        string folder=Path.Combine(Program.Work,$"cargo-sort-tcp-{list}");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        bool shared=list==12;
        if(shared)Sql(database,"UPDATE local_entry_accounts SET cargo_capacity=32,cargo_gold=12345");
        await using var fixture=await Fixture.Create(folder,database,commerce:CommerceTests.FixtureCatalog(equipment:true),
            prepareSort:_=>throw new InvalidOperationException("Cargo sorting should use saved item templates"));
        using var socket=await fixture.Open();await Enter(socket,accountCargo:shared);
        for(ushort sequence=800;sequence<803;sequence++)
        {
            await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),sequence);
            Check.Equal((byte)1,(await Expected(socket,1,21,sequence)).Body[0]);await Expected(socket,0,13,sequence);
        }
        foreach(var (source,destination,hint,sequence) in new (ushort,ushort,uint,ushort)[]{(9,2,2,803),(10,20,0,804)})
        {
            var request=new PacketWriter().U8(0).U16(source).U32(20).U32(1).U8(list).U16(destination).U32(hint).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            await Send(socket,19,request,sequence);Check.Equal((byte)1,(await Expected(socket,1,19,sequence)).Body[0]);
            Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[source]),(await Expected(socket,0,14,sequence)).Body);
            await Expected(socket,0,13,sequence);
        }
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var cargo=LocalItemRules.All(before).Where(x=>x.Location==list).OrderBy(x=>x.Slot).ToArray();Check.Equal(2,cargo.Length);
        Check.Equal((ushort)2,cargo[0].Slot);Check.Equal((ushort)20,cargo[1].Slot);
        Sql(database,"CREATE TRIGGER reject_cargo_sort BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cargo sort rollback'");
        byte[] requestSort=[6,0,0,0,0x10,list,0x18,20,0x20,0];
        byte[] rejected=[0,0,0,4,0,0,0,8,list,0x10,0];
        byte[] accepted=[1,4,0,0,0,8,list,0x10,0];
        await Send(socket,20,requestSort,805);
        Check.Bytes(rejected,(await Expected(socket,1,20,805)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_cargo_sort");
        await Send(socket,20,requestSort,806);var projection=await Expected(socket,0,13,806);
        Check.Bytes(accepted,(await Expected(socket,1,20,806)).Body);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Bytes(LocalAssetsModule.CargoPacket(after,list),projection.Body);Check.Equal(before.Revision+1,after.Revision);
        Check.Equal(before.AccountRevision+(shared?1:0),after.AccountRevision);Check.Equal(before.AccountCargoGold,after.AccountCargoGold);Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
        for(int index=0;index<cargo.Length;index++)Check.True(LocalItemRules.Same(cargo[index] with {Slot=(ushort)index},LocalItemRules.All(after).Single(x=>x.InstanceId==cargo[index].InstanceId)));
        foreach(var row in LocalItemRules.All(before).Where(x=>x.Location!=list))Check.True(LocalItemRules.Same(row,LocalItemRules.All(after).Single(x=>x.InstanceId==row.InstanceId)));
        foreach(ushort sequence in new ushort[]{806,807})
        {
            await Send(socket,20,requestSort,sequence);await Expected(socket,0,13,sequence);Check.Bytes(accepted,(await Expected(socket,1,20,sequence)).Body);
            Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
        }
        await Send(socket,20,[..requestSort[..^1],1],808);
        Check.Bytes(rejected,(await Expected(socket,1,20,808)).Body);
        await Send(socket,20,requestSort,809);await Expected(socket,0,13,809);await Expected(socket,1,20,809);
        using var reconnect=await fixture.Open();await Enter(reconnect,accountCargo:shared);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        foreach(var row in LocalItemRules.All(after))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(x=>x.InstanceId==row.InstanceId)));
    }
    private static async Task InventorySortTcp()
    {
        string folder=Path.Combine(Program.Work,"inventory-sort-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        await using var fixture=await Fixture.Create(folder,database,commerce:CommerceTests.FixtureCatalog(equipment:true));
        using var socket=await fixture.Open();await Enter(socket);
        long SortAudit()
        {
            using var db=Open(database);using var query=new MySqlCommand("SELECT COUNT(*) FROM local_inventory_audit WHERE action='Sort'",db);
            return Convert.ToInt64(query.ExecuteScalar());
        }
        for(ushort sequence=700;sequence<703;sequence++)
        {
            await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),sequence);
            Check.Equal((byte)1,(await Expected(socket,1,21,sequence)).Body[0]);await Expected(socket,0,13,sequence);
        }
        foreach(var (from,to,sequence) in new (ushort,ushort,ushort)[]{(9,18,703),(10,25,704)})
        {
            var move=new PacketWriter().U8(0).U16(from).U32(20).U32(1).U8(0).U16(to).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            await Send(socket,19,move,sequence);Check.Equal((byte)1,(await Expected(socket,1,19,sequence)).Body[0]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(to,LocalItemRules.All(saved).Single(row=>row.Slot==to).Slot);
        }
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var sortedIds=LocalItemRules.All(before).OrderBy(x=>x.Slot).Select(x=>x.InstanceId).ToArray();
        Check.Equal(3,sortedIds.Length);
        Sql(database,"CREATE TRIGGER reject_sort BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='sort rollback'");
        await Send(socket,20,Convert.FromHexString("06000000100018012000"),705);
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,705)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Check.Equal(before.Revision,fixture.Account.Selected!.Revision);
        Check.Equal(0L,SortAudit());
        Sql(database,"DROP TRIGGER reject_sort");
        await Send(socket,20,Convert.FromHexString("06000000100018012000"),706);
        var bag=await Expected(socket,0,13,706);
        Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,706)).Body);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(before.Revision+1,after.Revision);Check.Bytes(LocalAssetsModule.BagPacket(after),bag.Body);
        Check.Equal(5L,SortAudit());
        for(int index=0;index<sortedIds.Length;index++)
        {
            var original=LocalItemRules.All(before).Single(x=>x.InstanceId==sortedIds[index]);
            var actual=LocalItemRules.All(after).Single(x=>x.InstanceId==sortedIds[index]);
            Check.True(LocalItemRules.Same(original with {Slot=(ushort)(9+index)},actual));
        }
        foreach(ushort sequence in new ushort[]{706,707})
        {
            await Send(socket,20,Convert.FromHexString("06000000100018012000"),sequence);
            Check.Bytes(bag.Body,(await Expected(socket,0,13,sequence)).Body);
            Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,sequence)).Body);
            Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
            Check.Equal(5L,SortAudit());
        }
        await Send(socket,20,Convert.FromHexString("06000000100018012007"),708);
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,708)).Body);
        Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
        await Send(socket,20,Convert.FromHexString("060000001000180120FF"),709);
        // A truncated varint closes this connection; reconnect recovers the committed inventory.
        await Check.ThrowsAsync<EndOfStreamException>(async()=>{await Read(socket);});
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        foreach(var row in LocalItemRules.All(after))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(x=>x.InstanceId==row.InstanceId)));
    }
}
