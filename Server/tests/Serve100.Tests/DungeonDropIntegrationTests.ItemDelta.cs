using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class SplitStackDrops:ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,BatchDrops.Stack){StackCount=2},new(0,BatchDrops.Stack){StackCount=2}];
    }
    private static async Task OrdinaryPickupDelta()
    {
        foreach(bool acquisition in new[]{false,true})
        {
            await using var f=await Fixture.Create(dropCatalog:new SplitStackDrops(),acquisitionProjection:acquisition);
            ushort id=await SeedSealInventory(f,(_,_)=>
                [new LocalAssetGrant(Equipment,28,new(123456789,45)),new(BatchDrops.Stack,2,new(0,0)),
                    ..Enumerable.Range(1,19).Select(i=>new LocalAssetGrant(BatchDrops.Stack with {TemplateId=(uint)(420001+i)},1,new(0,0))),
                    ..Enumerable.Range(1,22).Select(i=>new LocalAssetGrant(BatchDrops.Stack with
                        {TemplateId=(uint)(430001+i),FirstBagSlot=65,LastBagSlot=120},1,new(0,0)))]);
            using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            Check.Equal(70,LocalItemRules.All(f.Assets).Length);var original=f.Assets;
            var originalStack=original.Items.Single(row=>row.Template.TemplateId==420001);
            await Kill(socket,Death(402,id),20,10);long revision=f.Character.Revision;var beforePickup=f.Assets;
            await SealFailure(f,true);await LocalEntryTests.Send(socket,43,ItemPickup,21);
            Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,21)).Body);await Barrier(socket,22);
            Check.Equal(revision,f.Character.Revision);Check.True(LocalItemRules.SameAssets(beforePickup,f.Assets));
            Check.Equal(2,f.Run.GroundDrops.Count);await SealFailure(f,false);
            await LocalEntryTests.Send(socket,43,ItemPickup,23);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,23)).Body);
            var notice=(await LocalEntryTests.ReadExpected(socket,0,39,23)).Body;
            Check.Equal((ushort)121,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(16)));
            byte[] update=(await LocalEntryTests.ReadExpected(socket,0,14,23)).Body;
            Check.Equal(3+2*153,update.Length);Check.Bytes([0,2,0],update[..3]);
            ushort[] slots=[121,141];
            for(int i=0;i<slots.Length;i++)Check.Bytes([..Core(slots[i],420001,i==0?3U:1U,0),..new byte[34]],update.AsSpan(3+i*153,153).ToArray());
            await Barrier(socket,24);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==13&&t.Payload?.Sequence==23));
            Check.Equal(originalStack.InstanceId,f.Assets.Items.Single(row=>row.Slot==121).InstanceId);
            foreach(var row in LocalItemRules.All(original).Where(row=>row.InstanceId!=originalStack.InstanceId))
                Check.True(LocalItemRules.Same(row,LocalItemRules.All(f.Assets).Single(after=>after.InstanceId==row.InstanceId)));
            var receipt=f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,0x01920001)];
            Check.Equal(2,receipt.Grants.Length);Check.Equal(2UL,receipt.Grants.Aggregate(0UL,(sum,row)=>sum+row.Granted));
            var second=ItemPickup.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(second,0x01920002);
            await LocalEntryTests.Send(socket,43,second,25);await LocalEntryTests.ReadExpected(socket,1,43,25);await LocalEntryTests.ReadExpected(socket,0,39,25);
            Check.ConsumableSlot((await LocalEntryTests.ReadExpected(socket,0,14,25)).Body,141,420001,3);await Barrier(socket,26);
            var moved=(LocalAssetsOutcome)(await f.Owner.SubmitAsync(new LocalAssetsMoveCommand(new(25,0,141,420001,3,0,150,0,0,uint.MaxValue,0,0)),f.Token)).Outcome!;
            Check.Equal(LocalAssetsStatus.Moved,moved.Result);var committed=f.Assets;revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,43,ItemPickup,28);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,28)).Body);
            var replayUpdate=(await LocalEntryTests.ReadExpected(socket,0,14,28)).Body;
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(replayUpdate.AsSpan(1)));
            var replaySlots=Enumerable.Range(0,2).Select(i=>BinaryPrimitives.ReadUInt16LittleEndian(replayUpdate.AsSpan(3+i*153))).ToArray();
            Check.True(replaySlots.SequenceEqual(new ushort[]{121,150}));
            var recovery=(await LocalEntryTests.ReadExpected(socket,0,13,28)).Body;
            Check.Equal((ushort)73,BinaryPrimitives.ReadUInt16LittleEndian(recovery.AsSpan(3)));
            var recoveredSlots=Enumerable.Range(0,73).Select(i=>BinaryPrimitives.ReadUInt16LittleEndian(recovery.AsSpan(5+i*153))).ToArray();
            Check.True(!recoveredSlots.Contains((ushort)141)&&recoveredSlots.Contains((ushort)150));
            await Barrier(socket,29);Check.Equal(revision,f.Character.Revision);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==39&&t.Payload?.Sequence==28));
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
            Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(account,f.Token)));
        }
    }
}
