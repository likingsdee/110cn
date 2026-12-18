using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task SortOrdersTcp()
    {
        string folder=Path.Combine(Program.Work,"avatar-sort-orders-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await SeedSort(path);var catalog=new AssetsTests.SortCatalog();
        catalog.Items[100]=new(1,"avatar");catalog.Items[101]=new(9,"avatar");catalog.Items[102]=new(4,"avatar");
        int prepared=0;await using var f=await Fixture.Create(folder,path,sorting:catalog,prepareSort:sources=>prepared+=sources.Count());
        using var socket=await f.Open();await Enter(socket);var initial=f.Account.Selected!.Gameplay.SpecialAssets;
        Sql(path,"CREATE TRIGGER reject_avatar_order BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='avatar order rollback'");
        await Send(socket,20,Convert.FromHexString("06000000100118082001"),700);Check.Bytes(Convert.FromHexString("0000000400000008011000"),(await Expected(socket,1,20,700)).Body);
        Check.True(LocalSpecialAssetsRules.SameState(initial,f.Account.Selected!.Gameplay.SpecialAssets));Sql(path,"DROP TRIGGER reject_avatar_order");
        await Success(1,701);Check.Equal(102u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Location==1&&r.Slot==0).Template.TemplateId);
        long revision=f.Account.Selected.Revision;await Success(1,702);Check.Equal(revision,f.Account.Selected.Revision);
        await Success(3,703);Check.Equal(100u,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Location==1&&r.Slot==0).Template.TemplateId);
        var final=f.Account.Selected.Gameplay.SpecialAssets;
        foreach(var row in initial.Items)
        {
            var actual=final.Items.Single(r=>r.InstanceId==row.InstanceId);Check.True(LocalSpecialAssetsRules.Same(row with {Slot=actual.Slot},actual));
            if(row.Attributes.Locked||row.Location!=1)Check.Equal(row.Slot,actual.Slot);
        }
        Check.True(prepared>=3);using var reconnect=await f.Open();await Enter(reconnect);
        Check.True(LocalSpecialAssetsRules.SameState(final,f.Account.Selected!.Gameplay.SpecialAssets));
        async Task Success(byte order,ushort seq)
        {
            await Send(socket,20,[6,0,0,0,0x10,1,0x18,8,0x20,order],seq);
            var bag=await Expected(socket,0,13,seq);
            Check.Bytes(LocalSpecialAssetsPackets.AvatarBag(f.Account.Selected!.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray()),bag.Body);
            Check.Bytes(Convert.FromHexString("010400000008011000"),(await Expected(socket,1,20,seq)).Body);
        }
    }
}
