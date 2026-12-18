using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task PotionTcp()
    {
        string folder=Path.Combine(Program.Work,"potion-native-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seed=await PotionTests.Fixture.CreateMySql(database.Database);await seed.F.EntryStore.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        await using var fixture=await Fixture.Create(folder,database,potions:new PotionTests.Catalog());
        byte[] hp=Convert.FromHexString("410000040302010A00000000000000"),mp=Convert.FromHexString("420000050302010B00000000000000");
        using(var socket=await fixture.Open())
        {
            await Enter(socket,nativeSequenceStart:697);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,44,hp,701);
            Check.Bytes(Convert.FromHexString("01410000040302010A000000"),(await Expected(socket,1,44,701)).Body);
            var bag=(await Expected(socket,0,14,701)).Body;Check.Equal((byte)0,bag[0]);
            Check.Equal(2800u,fixture.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(revision+1,fixture.Account.Selected.Revision);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var row=LocalItemRules.All(saved).Single(i=>i.Template.TemplateId==10);Check.Equal(2u,row.Count);
            Check.Equal(65,(int)row.Slot);Check.Equal(0,saved.Receipts.Count);
            // Replaying success would invoke the native recovery and decrement twice.
            // The replay instead releases pending via the full failure envelope and synchronizes the source slot.
            await Send(socket,44,hp,701);Check.Bytes(Convert.FromHexString("00000000040302010A000000"),(await Expected(socket,1,44,701)).Body);
            Check.Bytes(bag,(await Expected(socket,0,14,701)).Body);Check.Equal(saved.Revision,fixture.Account.Selected.Revision);
            await Send(socket,44,hp,702);Check.Bytes(Convert.FromHexString("00000000040302010A000000"),(await Expected(socket,1,44,702)).Body);
            await CashCartBarrier(socket,703);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Sql(database,"CREATE TRIGGER reject_potion_tcp BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='potion tcp rollback'");
            await Send(socket,44,mp,704);Check.Bytes(Convert.FromHexString("00000000050302010B000000"),(await Expected(socket,1,44,704)).Body);
            await CashCartBarrier(socket,705);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Check.Equal(500u,fixture.Account.Selected.Gameplay.Progression.Mp);Check.True(!fixture.Account.Selected.Gameplay.PotionCooldowns.ContainsKey("group:1"));
            Sql(database,"DROP TRIGGER reject_potion_tcp");
            await Send(socket,44,mp,706);Check.Bytes(Convert.FromHexString("01420000050302010B000000"),(await Expected(socket,1,44,706)).Body);await Expected(socket,0,14,706);
            Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);
            // Unsupported effects take a bounded failure without dispatching a different gameplay command.
            var unknown=(byte[])hp.Clone();BinaryPrimitives.WriteUInt32LittleEndian(unknown.AsSpan(7),999);
            await Send(socket,44,unknown,707);Check.Equal((byte)0,(await Expected(socket,1,44,707)).Body[0]);await CashCartBarrier(socket,708);
        }
        using(var reconnect=await fixture.Open())
        {
            await Enter(reconnect,nativeSequenceStart:705);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2800u,fixture.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);
            await Send(reconnect,44,hp,709);Check.Bytes(Convert.FromHexString("00000000040302010A000000"),(await Expected(reconnect,1,44,709)).Body);
            await CashCartBarrier(reconnect,710);Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            // Two fresh uses advance the revision and replace the most recent C44 replay.
            // Item13 has no cooldown, so a replay has to be fenced by its old request identity.
            byte[] mixed=Convert.FromHexString("440000060302010D00000000000000");
            var request=LocalPotionPackets.Read(mixed);
            foreach(ushort sequence in new ushort[]{711,712})
            {
                await Send(reconnect,44,mixed,sequence);
                Check.Bytes(LocalPotionPackets.Accepted(request),(await Expected(reconnect,1,44,sequence)).Body);
                Check.ConsumableSlot((await Expected(reconnect,0,14,sequence)).Body,68,13,(uint)(713-sequence));
            }
            var twice=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var revised=fixture.Account;
            await Send(reconnect,44,mixed,711);
            Check.Bytes(LocalPotionPackets.Rejected(request),(await Expected(reconnect,1,44,711)).Body);
            Check.ConsumableSlot((await Expected(reconnect,0,14,711)).Body,68,13,1);
            Check.Equal(revised,fixture.Account);
            Check.True(LocalItemRules.SameAssets(twice,await fixture.Store.ReadAssetsAsync(revised,default)));
            await Send(reconnect,44,mixed,713);
            Check.Bytes(LocalPotionPackets.Accepted(request),(await Expected(reconnect,1,44,713)).Body);
            Check.ConsumableSlot((await Expected(reconnect,0,14,713)).Body,68,0,0);
            // An unchecked inventory index must never reach the native failure pointer lookup.
            var malformed=(byte[])hp.Clone();malformed[2]=255;await Send(reconnect,44,malformed,714);
            Check.Equal(0,await reconnect.ReceiveAsync(new byte[1],System.Net.Sockets.SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }
}
