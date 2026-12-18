using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class CubeSaleCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>id switch {3262=>80,3037=>20,_=>throw new InvalidDataException()};
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint npc){if(npc!=2)throw new InvalidDataException();}
        public void RequireSale(LocalCharacter c,uint npc,uint shop){RequireNpc(c,npc);if(shop!=15)throw new InvalidDataException();}
    }
    private static async Task SharedCubeSaleTcp()
    {
        string folder=Path.Combine(Program.Work,"shared-cube-sale-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        var store=(await database.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        LocalItemTemplate Material(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,Hash);
        var granted=LocalAssetsRules.PlanGrant(account,before,new(Material(3262),25,new(0,0)),new(Material(3037),3,new(0,0)));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,granted,default)){write.Commit();account=write.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        await using var fixture=await Fixture.Create(folder,database,commerce:new CubeSaleCatalog());
        using var socket=await fixture.Open();await Enter(socket);
        var initial=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var goldCube=initial.Items.Single(x=>x.Slot==368);
        byte[] request=Convert.FromHexString("020000000F000000010070010A000000F5020000");
        await Send(socket,22,request,901);
        byte[] ack=(await Expected(socket,1,22,901)).Body;Check.Bytes(Convert.FromHexString("0114050000010000000070010A000000"),ack);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(1300L,after.Gold);
        Check.Bytes(LocalAssetsModule.BagPacket(after),(await Expected(socket,0,13,901)).Body);
        Check.True(LocalItemRules.Same(goldCube with {Count=15},after.Items.Single(x=>x.Slot==368)));
        Check.Equal(initial.AccountRevision+1,after.AccountRevision);Check.Equal(initial.Revision+1,after.Revision);
        await Send(socket,22,request,901);Check.Bytes(ack,(await Expected(socket,1,22,901)).Body);await Expected(socket,0,13,901);
        Check.True(LocalItemRules.SameAssets(after,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        byte[] tooMany=new PacketWriter().U32(2).U32(15).U8(1).U8(0).U16(368).U32(16).U32(768).Bytes();
        await Send(socket,22,tooMany,910);Check.Bytes([0,4,0],(await Expected(socket,1,22,910)).Body);Check.Bytes(LocalServerNoticePackets.Announcement("出售失败：出售数量超过当前持有数量。"),(await Expected(socket,0,488,910)).Body);
        Check.True(LocalItemRules.SameAssets(after,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        byte[] batch=new PacketWriter().U32(2).U32(15).U8(2).U8(0).U16(368).U32(15).U32(766)
            .U8(0).U16(367).U32(3).U32(740).Bytes();
        Sql(database,"CREATE TRIGGER reject_cube_sale BEFORE DELETE ON local_shared_material_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cube sale rollback'");
        await Send(socket,22,batch,902);Check.Bytes([0,4,0],(await Expected(socket,1,22,902)).Body);await Expected(socket,0,488,902);
        Check.True(LocalItemRules.SameAssets(after,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_cube_sale");
        await Send(socket,22,batch,903);Check.Equal((byte)1,(await Expected(socket,1,22,903)).Body[0]);
        var sold=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(2560L,sold.Gold);Check.Equal(0,sold.Items.Length);
        Check.Bytes(LocalAssetsModule.BagPacket(sold),(await Expected(socket,0,13,903)).Body);
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(sold.Gold,restored.Gold);Check.Equal(0,restored.Items.Length);
    }
}
