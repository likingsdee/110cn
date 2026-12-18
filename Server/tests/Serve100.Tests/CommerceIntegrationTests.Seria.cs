using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task SeriaExchangeTcp()
    {
        var catalog=SeriaExchangeTests.Catalog();var offer=catalog.SeriaExchange!;
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seeded=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);
        await SeriaExchangeTests.SeedCoins(seeded,offer,DateTimeOffset.UtcNow);
        await seeded.EntryStore.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
        string folder=Path.Combine(Program.Work,"seria-tcp");Directory.CreateDirectory(folder);
        await seeded.DisposeAsync();
        byte[] request=Convert.FromHexString("B6A23F1D010000000F0000000200000000");
        byte[] counts=Convert.FromHexString("01000000000000000001000000B6A23F1D0100000000000000");
        Guid gift;
        await using(var fixture=await Fixture.Create(folder,database,commerce:catalog,items:new SeriaExchangeTests.Items(offer)))
        {
            using var socket=await fixture.Open();await Enter(socket,commonInventory:true);
            await Send(socket,707,[2,0,0,0],29);var empty=counts.ToArray();empty[17]=0;
            Check.Bytes(empty,(await Expected(socket,1,707,29)).Body);
            await Send(socket,21,request,30);var ack=(await Expected(socket,1,21,30)).Body;
            Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);
            Check.Equal(490709686u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
            Check.Bytes(counts,(await Expected(socket,1,707,30)).Body);
            Check.Equal((byte)45,(await Expected(socket,0,13,30)).Body[0]);
            Check.Equal((byte)0,(await Expected(socket,0,13,30)).Body[0]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);gift=saved.Items.Single(r=>r.Location==0).InstanceId;
            Check.Equal(32u,saved.Items.Single(r=>r.Location==45).Count);long revision=saved.Revision;
            await Send(socket,21,request,31);Check.Bytes([0,0,0],(await Expected(socket,1,21,31)).Body);
            Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("该商品已达到购买上限。"),(await Expected(socket,0,488,31)).Body);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
        }
        await using(var restarted=await Fixture.Create(folder,database,commerce:catalog,items:new SeriaExchangeTests.Items(offer)))
        {
            using var socket=await restarted.Open();await Enter(socket,commonInventory:true);
            await Send(socket,707,[2,0,0,0],32);Check.Bytes(counts,(await Expected(socket,1,707,32)).Body);
            var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);
            Check.Equal(gift,saved.Items.Single(r=>r.Location==0).InstanceId);Check.Equal(32u,saved.Items.Single(r=>r.Location==45).Count);
        }
    }
}
