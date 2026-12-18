using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task EquipmentTextureTcp()=>EquipmentTextureTcp(false);
    private static async Task EquipmentTextureTcp(bool portable)
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"texture");
        var catalog=new EquipmentTextureTests.Catalog(38);
        if(portable)
        {
            var store=await database.OpenStoreAsync();LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
            {select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);
            var costs=LocalItemRules.All(assets).Where(row=>row.Template.TemplateId is EquipmentCraftTests.Material or EquipmentCraftTests.Bead)
                .Select(row=>new LocalAssetDebit(row.InstanceId,row.Count,row)).ToImmutableArray();
            var next=LocalAssetMutations.PlanChange(account,assets,costs,
                [LocalGiftBoxRules.Grant(catalog.Get(EquipmentTextureTests.Voucher)!,1,DateTimeOffset.UtcNow)],new(Gold:-assets.Gold));
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,default))
            {write.Commit();account=write.ProposedAccount;}
            using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
            catalog.Denied=true; // An ordinary NPC request cannot qualify in this scene.
        }
        await using var fixture=await Fixture.Create(folder,database,items:catalog,craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var original=CraftItem(before,EquipmentTextureTests.Source);var request=new byte[]{checked((byte)original.Slot),0,1,255,255,255,255};
        if(portable)
        {
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(3),checked((int)EquipmentTextureTests.Voucher));
            // CraftSeed puts the armor in slot10, matching the real decoded body.
            Check.Bytes(Convert.FromHexString("0A00012AA23F1D"),request);
            var wrong=request.ToArray();BinaryPrimitives.WriteInt32LittleEndian(wrong.AsSpan(3),65);
            await Send(socket,1538,wrong,1929);Check.Bytes([0,17,0],(await Expected(socket,1,1538,1929)).Body);
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        }
        Sql(database,"CREATE TRIGGER reject_texture_tcp BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='texture TCP rollback'");
        await Send(socket,1538,request,1930);Check.Bytes([0,17,0],(await Expected(socket,1,1538,1930)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_texture_tcp");
        await Send(socket,1538,request,1931);await Projection(1931);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var changed=CraftItem(saved,EquipmentTextureTests.Output);
        Check.Equal(original.InstanceId,changed.InstanceId);Check.Equal(original.Attributes,changed.Attributes);Check.Bytes(original.Detail.ToArray(),changed.Detail.ToArray());
        if(portable)
        {
            Check.Equal(0L,saved.Gold);Check.True(LocalItemRules.All(saved).All(row=>row.Template.TemplateId!=EquipmentTextureTests.Voucher));
        }
        else
        {
            Check.Equal(before.Gold-100,saved.Gold);Check.Equal(18u,CraftItem(saved,EquipmentCraftTests.Material).Count);
            Check.Equal(2u,CraftItem(saved,EquipmentCraftTests.Bead).Count);
        }
        await Send(socket,1538,request,1931);await Projection(1931);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        // A fresh click selecting the current texture is rejected with native error17 without another debit.
        await Send(socket,1538,request,1932);Check.Bytes([0,17,0],(await Expected(socket,1,1538,1932)).Body);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        if(!portable)
        {
            catalog.Denied=true;await Send(socket,1538,request,1931);Check.Bytes([0,17,0],(await Expected(socket,1,1538,1931)).Body);
            catalog.Denied=false;
        }
        else
        {
            var again=request.ToArray();again[2]=2;
            await Send(socket,1538,again,1933);Check.Bytes([0,17,0],(await Expected(socket,1,1538,1933)).Body);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        }
        var cold=await database.OpenStoreAsync();Check.True(LocalItemRules.SameAssets(saved,await cold.ReadAssetsAsync(fixture.Account,default)));
        if(!portable)
        {
            // Exhaust the remaining two beads, then prove C1538 returns native insufficient-material error22.
            foreach(var (sel,seq,expectedId) in new (byte,ushort,uint)[]{(2,1935,7122u),(3,1936,7123u)})
            {
                var nextReq=request.ToArray();nextReq[2]=sel;
                await Send(socket,1538,nextReq,seq);
                var bag=(await Expected(socket,0,13,seq)).Body;
                Check.Equal(expectedId,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,expectedId).AsSpan(2)));
                Check.Bytes([1],(await Expected(socket,1,1538,seq)).Body);
            }
            var depleted=request.ToArray();depleted[2]=4;
            await Send(socket,1538,depleted,1937);Check.Bytes([0,22,0],(await Expected(socket,1,1538,1937)).Body);
        }
        await CashCartBarrier(socket,1938);
        async Task Projection(ushort sequence)
        {
            var bag=(await Expected(socket,0,13,sequence)).Body;
            byte[] row=CraftBagRow(bag,EquipmentTextureTests.Output);
            Check.Equal(EquipmentTextureTests.Output,BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2)));
            Check.Bytes([1],(await Expected(socket,1,1538,sequence)).Body);
        }
    }
}
