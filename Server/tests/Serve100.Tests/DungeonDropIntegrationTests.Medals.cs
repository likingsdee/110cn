using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class MedalDropsCatalog : ILocalDungeonDropCatalog
    {
        private readonly LocalIndependentDropCatalog _catalog=LocalIndependentDropCatalog.Parse("[independent drop]\n"
            +"0 101 100380021 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n[/independent drop]",[MedalDropTests.Template]);
        public string Hash=>_catalog.Hash;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>_catalog.Roll(run,actor,monster);
    }
    private static async Task MedalDrops()
    {
        await using var f=await Fixture.Create(dropCatalog:new MedalDropsCatalog());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"MEDALDROP",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] death=Death(402,id),notice=await Kill(socket,death,20,10);
        var drop=f.Run.GroundDrops[0x01920001];var reward=drop.Reward;
        Check.Equal(MedalDropTests.Template,reward.Template);Check.Equal((ushort)0,reward.Durability);
        AssertGroundNotice(notice,402,id,0x01920001,1,reward);Check.True(f.Assets.Items.IsEmpty);
        long revision=f.Character.Revision;await SealFailure(f,true);
        await LocalEntryTests.Send(socket,43,ItemPickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);
        await Barrier(socket,23);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,f.Token)).Items.IsEmpty);await SealFailure(f,false);
        byte[] core=Core(0,100380021,reward.QualitySeed,0);
        await PickMedal(socket,id,24,core,false);var item=f.Assets.Items.Single();var uid=item.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal((ushort)0,item.Attributes.Durability);Check.Equal(MedalDropTests.Template,item.Template);
        Check.True(item.Detail.IsEmpty);revision=f.Character.Revision;
        Check.Equal((byte)38,item.Location);Check.Equal((ushort)0,item.Slot);
        await PickMedal(socket,id,26,core,true);Check.Equal(revision,f.Character.Revision);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);Check.Equal(2,durable.Receipts.Count);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);var packets=await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Items.Single();Check.Equal(uid,restored.InstanceId);Check.Equal(MedalDropTests.Template,restored.Template);
        Check.Equal(item.Attributes,restored.Attributes);Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());
        Check.Equal(2,f.Assets.Receipts.Count);
        var nativeBag=packets.Single(p=>p.Opcode==13&&p.Body[0]==38).Body;
        Check.Bytes(new byte[]{38,1,0},nativeBag[..3]);Check.Bytes(core,nativeBag[3..]);
        Check.Equal((byte)38,restored.Location);Check.Equal((ushort)0,restored.Slot);
        // Native CMD19 moves the complete instance between list38 and worn32.
        // Include the empty-source reverse form used by the inventory UI.
        await MoveMedal(false,44);await MoveMedal(true,45);
        var returned=(await f.Store.ReadAssetsAsync(f.Account,f.Token)).Items.Single();
        Check.True(LocalItemRules.Same(restored,returned));Check.Equal(uid,returned.InstanceId);
        async Task MoveMedal(bool unequip,ushort sequence)
        {
            byte[] body=new byte[28];body[0]=38;body[11]=3;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(unequip?14:3),100380021);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),1);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12),32);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(22),uint.MaxValue);
            await LocalEntryTests.Send(reconnect,19,body,sequence);
            Check.Bytes([1,38,0,0,1,0,0,0,3,32,0],(await LocalEntryTests.ReadExpected(reconnect,1,19,sequence)).Body);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(reconnect,0,13,sequence)).Body[0]);
            var inventory=(await LocalEntryTests.ReadExpected(reconnect,0,13,sequence)).Body;
            if(unequip){Check.Bytes([38,1,0],inventory[..3]);Check.Bytes(core,inventory[3..]);}
            else Check.Bytes([38,0,0],inventory);
            var worn=(await LocalEntryTests.ReadExpected(reconnect,0,14,sequence)).Body;
            Check.Equal(3+14*153,worn.Length);Check.Equal(unequip?uint.MaxValue:100380021U,
                BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(3+13*153+2)));
            await LocalEntryTests.ReadExpected(reconnect,0,2,sequence);
            Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        }
    }
    private static async Task PickMedal(Socket socket,ushort id,ushort seq,byte[] core,bool replay)
    {
        await LocalEntryTests.Send(socket,43,ItemPickup,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
        if(!replay)
        {
            var expected=new byte[19];ItemPickup.AsSpan(0,4).CopyTo(expected);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,seq)).Body);
        }
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body);
        foreach(ushort op in new ushort[]{14,13})
        {
            var body=(await LocalEntryTests.ReadExpected(socket,0,op,seq)).Body;
            Check.Equal(156,body.Length);Check.Bytes([38,1,0],body[..3]);Check.Bytes([..core,..new byte[34]],body[3..]);
        }
        var ordinary=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;
        Check.Equal(311,ordinary.Length);Check.Bytes([0,0,0,2,0],ordinary[..5]);
    }
    private static async Task PickOrdinaryGroundItem(Socket socket,ushort id,ushort seq,byte[] core,bool replay)
    {
        await LocalEntryTests.Send(socket,43,ItemPickup,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
        if(!replay)
        {
            var expected=new byte[19];ItemPickup.AsSpan(0,4).CopyTo(expected);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(16),9);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,seq)).Body);
        }
        var update=(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body;
        Check.Equal(156,update.Length);Check.Bytes(new byte[]{0,1,0},update.AsSpan(0,3).ToArray());Check.Bytes([..core,..new byte[34]],update.AsSpan(3).ToArray());
        if(!replay)return;
        var bag=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));Check.Equal(464,bag.Length);
        Check.Bytes(core,bag.AsSpan(5+2*153,119).ToArray());
    }
}
