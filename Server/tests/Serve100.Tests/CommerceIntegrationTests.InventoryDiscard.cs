using MySqlConnector;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class NoFate : ILocalFateCatalog {public LocalFateDefinition? Definition=>null;}
    internal static async Task InventoryDiscardTcp()
    {
        string folder=Path.Combine(Program.Work,"discard-tcp");Directory.CreateDirectory(folder);await using var database=await CommerceTestDatabase.CreateAsync();
        await Seed(database);var store=await database.OpenStoreAsync();
        await using(var owner=Owner(store))
        {
            await Enter(owner);
            var draft=new LocalSystemMailDraft("Synthetic","Discard","Independent ordinary fixture",0,
                [new(new Items().Get(10)!,5,new(0,0),new byte[119].ToImmutableArray()),new(new Items().Get(20)!,1,new(123,10),new byte[119].ToImmutableArray())]);
            await Run(owner,new LocalSystemMailCommand("synthetic-discard-fixture",draft,1));
            var claims=Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Select(a=>a.ClaimId).ToImmutableArray();
            await Run(owner,new LocalMailClaimCommand(980,claims));await owner.SubmitAsync(new LocalExitCommand(0));
        }
        await using var fixture=await Fixture.Create(folder,database,items:new InventoryDiscardTests.Items(),fate:new NoFate());
        using var socket=await fixture.Open();await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var stack=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
        Check.Equal((ushort)65,stack.Slot);
        byte[] request=Convert.FromHexString("0E00000010001A0808011041180A2002200000");
        Sql(database,"CREATE TRIGGER reject_discard_tcp BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='discard TCP rollback'");
        await Send(socket,18,request,981);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),(await Expected(socket,1,18,981)).Body);
        Check.Bytes(LocalServerNoticePackets.Announcement("丢弃失败：物品保存失败，请稍后重试。"),(await Expected(socket,0,488,981)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_discard_tcp");
        await Send(socket,18,request,982);Check.Bytes(Convert.FromHexString("010C000000080012060841100218011800"),(await Expected(socket,1,18,982)).Body);
        await Expected(socket,0,13,982);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(3u,LocalItemRules.All(after).Single(r=>r.Template.TemplateId==10).Count);
        Check.Equal(before.Gold,after.Gold);Check.Equal(stack.InstanceId,LocalItemRules.All(after).Single(r=>r.Template.TemplateId==10).InstanceId);
        await Send(socket,18,request,982);await Expected(socket,1,18,982);await Expected(socket,0,13,982);
        Check.True(LocalItemRules.SameAssets(after,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        var resetMarker=request.ToArray();resetMarker[^1]=1;await Send(socket,18,resetMarker,982);
        await Expected(socket,1,18,982);await Expected(socket,0,13,982);
        Check.True(LocalItemRules.SameAssets(after,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        byte[] weapon=Convert.FromHexString("0E00000010001A080801100918142001200000");
        await Send(socket,18,weapon,983);Check.Bytes(Convert.FromHexString("010C000000080012060809100118011800"),(await Expected(socket,1,18,983)).Body);
        await Expected(socket,0,13,983);
        Check.True(LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).All(r=>r.Template.TemplateId!=20));
        await Send(socket,18,weapon,984);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),(await Expected(socket,1,18,984)).Body);
        Check.Bytes(LocalServerNoticePackets.Announcement("丢弃失败：该位置已没有物品，请重新打开背包。"),(await Expected(socket,0,488,984)).Body);
        await Send(socket,18,request[..^1],985);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),(await Expected(socket,1,18,985)).Body);
        var invalid=request.ToArray();invalid[^1]=2;await Send(socket,18,invalid,986);Check.Bytes(LocalInventoryDiscardPackets.Rejected(),(await Expected(socket,1,18,986)).Body);
        Check.Bytes(LocalServerNoticePackets.Announcement("丢弃失败：当前物品状态不满足操作条件，请重新确认物品数量及所在位置。"),(await Expected(socket,0,488,986)).Body);
        var excessive=request.ToArray();
        excessive[excessive.Length-4]=10; // Count in the existing protobuf row.
        await Send(socket,18,excessive,987);await Expected(socket,1,18,987);
        Check.Bytes(LocalServerNoticePackets.Announcement("丢弃失败：丢弃数量超过当前持有数量。"),(await Expected(socket,0,488,987)).Body);
        await CashCartBarrier(socket,989);
        await Send(socket,3,[0],988);await Expected(socket,1,3,988);socket.Dispose();
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(3u,LocalItemRules.All(saved).Single().Count);Check.Equal(stack.InstanceId,LocalItemRules.All(saved).Single().InstanceId);Check.Equal(before.Gold,saved.Gold);
    }
}
