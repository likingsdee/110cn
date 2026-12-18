using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class PassiveGrounds : ILocalDungeonDropCatalog,ILocalDungeonObjectDropCatalog
    {
        public const ushort Code=13099;
        public string Hash=>new('D',64);
        public bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint code)
            =>code==Code&&room.PassiveObjectCodes.Count(c=>c==code)==1;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>[];
        public ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint code)
            =>[new(0,Equipment,23207,45){Reinforcement=7},new(17)];
    }
    private static async Task PassiveGroundPickupTcp()
    {
        var room=new LocalDungeonRoom(0,0,100,[new(101,5,0)]){PassiveObjectCodes=[PassiveGrounds.Code]};
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=Hash};
        await using var f=await Fixture.Create(definition:definition,dropCatalog:new PassiveGrounds());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"PASSIVEDROP",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        var death=Death(PassiveGrounds.Code,ushort.MaxValue);
        await LocalEntryTests.Send(socket,39,death,20);var notice=(await LocalEntryTests.ReadExpected(socket,0,38,20)).Body;
        Check.Equal(262,notice.Length);Check.Equal((byte)7,notice[18]);Check.Equal(23207U,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(14)));
        await LocalEntryTests.ReadExpected(socket,0,561,20);
        await LocalEntryTests.ReadExpected(socket,0,21,20);
        await LocalEntryTests.ReadExpected(socket,0,356,0);
        var equipment=f.Run.GroundDrops[0x332B0001];long revision=f.Character.Revision;
        Check.True(f.Run.DeadActors.IsEmpty);Check.True(f.Run.DeadPassiveObjects.Contains((0,0,(uint)PassiveGrounds.Code)));
        byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,0x332B0001);
        await Sql(f.Database,"CREATE TRIGGER passive_pickup_failure BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic passive pickup'");
        await LocalEntryTests.Send(socket,43,pickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);await Barrier(socket,23);
        Check.Equal(revision,f.Character.Revision);Check.True(f.Assets.Items.IsEmpty);Check.Equal(2,f.Run.GroundDrops.Count);
        await Sql(f.Database,"DROP TRIGGER passive_pickup_failure");
        byte[] core=Core(9,120,23207,45);core[10]=7;
        var first=await Pickup(socket,pickup,24,id,false,0,expectedItemCore:core);
        var item=f.Assets.Items.Single();var uid=item.InstanceId;Check.True(uid!=Guid.Empty);Check.Equal((byte)7,item.Attributes.Reinforcement);
        string sourceKey=LocalDungeonCombatRules.PassiveKey(f.Run,f.Run.Room!,PassiveGrounds.Code);
        Check.Equal(sourceKey,equipment.DeathKey);
        var source=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(f.Assets.Receipts[sourceKey].Input)!;
        Check.Equal("TrustedLocalClientPassiveObjectDropDeath/v2",source.Version);
        revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,death,26);Check.Bytes(Convert.FromHexString("2B3300000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,26)).Body);
        await Barrier(socket,27);Check.Equal(revision,f.Character.Revision);Check.Equal(1,f.Run.GroundDrops.Count);
        var replay=await Pickup(socket,pickup,28,id,false,0,replay:true,expectedItemCore:core);
        Check.Bytes(first.Update,replay.Update);Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(revision,f.Character.Revision);
        BinaryPrimitives.WriteUInt32LittleEndian(pickup,0x332B0002);
        await Pickup(socket,pickup,30,id,true,17,expectedItemCore:core);Check.Equal(17L,f.Assets.Gold);Check.True(f.Run.GroundDrops.IsEmpty);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal((byte)7,f.Assets.Items.Single().Attributes.Reinforcement);
        Check.Equal(17L,f.Assets.Gold);Check.Equal(3,f.Assets.Receipts.Count);
    }
}
