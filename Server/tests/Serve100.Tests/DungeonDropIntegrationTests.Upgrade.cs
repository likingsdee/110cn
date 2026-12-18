using System.Text.Json;
using Serve100.Game;
using System.Collections.Immutable;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class ReinforcedDrops(bool sealedItem) : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,sealedItem?Equipment with {PvfGiftItem=true,InitialSealed=true}:Equipment,345678901,45){Reinforcement=7}];
    }
    private static async Task ReinforcedEquipmentDrops()
    {
        foreach(bool sealedItem in new[]{false,true})
        {
        byte binding=sealedItem?(byte)1:(byte)0;
        await using var f=await Fixture.Create(dropCatalog:new ReinforcedDrops(sealedItem));using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"UPGRADED",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] notice=await Kill(socket,Death(402,id),20,10);
        Check.Equal(135,notice.Length);Check.Equal((byte)7,notice[18]);Check.Equal(binding,notice[21]);
        var drop=f.Run.GroundDrops[0x01920001];Check.Equal((byte)7,drop.Reward.Reinforcement);
        var receipt=f.Assets.Receipts[drop.DeathKey];
        var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        Check.Equal(drop,frozen.Drops.Single());Check.True(f.Assets.Items.IsEmpty);
        long revision=f.Character.Revision;
        await Sql(f.Database,"CREATE TRIGGER upgraded_pickup_failure BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic upgraded pickup'");
        await LocalEntryTests.Send(socket,43,ItemPickup,22);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);await Barrier(socket,23);
        Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,f.Token)).Items.IsEmpty);
        await Sql(f.Database,"DROP TRIGGER upgraded_pickup_failure");
        byte[] expected=Core(9,120,345678901,45);expected[10]=7;expected[13]=binding;
        var picked=await Pickup(socket,ItemPickup,24,id,false,0,expectedItemCore:expected);
        Check.Bytes(expected,picked.Update.AsSpan(3,119).ToArray());
        var item=f.Assets.Items.Single();Guid uid=item.InstanceId;Check.True(uid!=Guid.Empty);
        Check.Equal((byte)7,item.Attributes.Reinforcement);Check.Equal(binding,item.Attributes.Binding);
        Check.Equal((byte)7,item.Raw119[10]);Check.Equal(binding,item.Raw119[13]);
        revision=f.Character.Revision;
        var replay=await Pickup(socket,ItemPickup,26,id,false,0,replay:true,expectedItemCore:expected);
        Check.Bytes(picked.Update,replay.Update);Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(revision,f.Character.Revision);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Items.Single();Check.Equal(uid,restored.InstanceId);Check.Equal(item.Attributes,restored.Attributes);
        Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());Check.Equal(2,f.Assets.Receipts.Count);
        }
    }
}
