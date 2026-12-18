using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class BatchDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public static readonly LocalItemTemplate Stack=new(420001,LocalItemKind.Stackable,121,176,ushort.MaxValue,3,0,1,ushort.MaxValue,new('A',64));
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,Stack){StackCount=2},new(0,Stack){StackCount=2},ItemReward,GoldReward,
                new(0,null,123456789,45){Artifact=new(63501,LocalSpecialItemKind.PetArtifact,27,45,1,ushort.MaxValue,new('A',64))},
                new(0,null,234567891,45){Artifact=new(63501,LocalSpecialItemKind.PetArtifact,27,45,1,ushort.MaxValue,new('A',64))}];
    }
    private static LocalDungeonPickupCommand BatchPickup(uint key)
    {var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);return new(key,body.ToImmutableArray());}
    private static async Task PickupBatchAtomic()
    {
        await using var f=await Fixture.Create(2,dropCatalog:new BatchDrops());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BATCHMIX",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);await Kill(socket,Death(402,id),20,10);
        var before=f.Assets;long revision=f.Character.Revision;
        var commands=new uint[]{0x01920001,0x01920007,0x01920002,0x01920003,0x01920004,0x01920001,0x01920005,0x01920006}
            .Select(BatchPickup).ToImmutableArray();
        await SealFailure(f,true);
        var failed=(LocalDungeonPickupBatchOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupBatchCommand(commands),f.Token)).Outcome!;
        Check.True(failed.Items.All(row=>row.Result==LocalDungeonPickupStatus.Rejected));
        Check.Equal(revision,f.Character.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));Check.Equal(6,f.Run.GroundDrops.Count);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,f.Token)));
        await SealFailure(f,false);
        var batch=(LocalDungeonPickupBatchOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupBatchCommand(commands),f.Token)).Outcome!;
        Check.Equal(revision+1,f.Character.Revision);Check.Equal(6,batch.Items.Count(row=>row.Result==LocalDungeonPickupStatus.Accepted));
        Check.Equal(LocalDungeonPickupStatus.Rejected,batch.Items[1].Result);Check.Equal(LocalDungeonPickupStatus.Replay,batch.Items[5].Result);
        Check.Equal(0,f.Run.GroundDrops.Count);Check.Equal(17L,f.Assets.Gold);Check.Equal(7,f.Assets.Receipts.Count);
        var stacks=f.Assets.Items.Where(row=>row.Template.TemplateId==BatchDrops.Stack.TemplateId).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(2,stacks.Length);Check.Equal(3U,stacks[0].Count);Check.Equal(1U,stacks[1].Count);
        Check.Equal(2U,batch.Items[0].GrantedRows.Single().Granted);Check.Equal(stacks[0].InstanceId,batch.Items[0].Granted!.InstanceId);
        Check.Equal(2,batch.Items[2].GrantedRows.Length);Check.True(batch.Items[2].GrantedRows.All(row=>row.Granted==1));
        Check.Equal(2U,batch.Items[0].Assets!.Items.Single().Count);Check.Equal(0L,batch.Items[3].Assets!.Gold);
        Check.Equal(17L,batch.Items[4].Assets!.Gold);Check.Equal(17L,batch.Items[5].Assets!.Gold);
        Check.Equal(1,batch.Items[6].Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(2,batch.Items[7].Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(batch.Items[6].SpecialGranted!.InstanceId!=batch.Items[7].SpecialGranted!.InstanceId);
        Check.True(batch.Items.Where(row=>row.Result!=LocalDungeonPickupStatus.Rejected)
            .SelectMany(row=>row.GrantedRows).All(row=>row.InstanceId!=Guid.Empty));
        var replay=(LocalDungeonPickupBatchOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupBatchCommand(commands),f.Token)).Outcome!;
        Check.Equal(revision+1,f.Character.Revision);Check.Equal(7,replay.Items.Count(row=>row.Result==LocalDungeonPickupStatus.Replay));
        var cold=await f.ColdStoreAsync();var stored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(stored,f.Token)));
        Check.Equal(2,stored.Selected!.Gameplay.SpecialAssets.Items.Length);
        // An old committed replay can sit after new candidates. If the new
        // transaction fails, that replay must project only the durable baseline.
        await Kill(socket,Death(403,id),21,20);before=f.Assets;revision=f.Character.Revision;
        await SealFailure(f,true);
        var mixed=(LocalDungeonPickupBatchOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupBatchCommand(
            [BatchPickup(0x01930003),BatchPickup(0x01930004),BatchPickup(0x01920004)]),f.Token)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Rejected,mixed.Items[0].Result);Check.Equal(LocalDungeonPickupStatus.Rejected,mixed.Items[1].Result);
        Check.Equal(LocalDungeonPickupStatus.Replay,mixed.Items[2].Result);
        Check.True(LocalItemRules.SameAssets(before,mixed.Items[2].Assets!),"Rollback replay must not expose an uncommitted item or wallet projection");
        Check.Equal(revision,f.Character.Revision);Check.Equal(6,f.Run.GroundDrops.Count);await SealFailure(f,false);
    }
    private static async Task PickupBatchBarrier()
    {
        await using var f=await Fixture.Create(4,dropCatalog:new BurstGoldDrops());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BATCHGATE",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        for(int index=0;index<4;index++)await Kill(socket,Death((ushort)(402+index),id),(ushort)(20+index),10UL*(uint)(index+1));
        long revision=f.Character.Revision;
        byte[] Frame(uint key,ushort sequence)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,sequence,BatchPickup(key).CompleteBody.AsSpan());
        // The non-pickup barrier is included in the same TCP write. Collection
        // must leave it in the queue and the second run begins only afterward.
        var frames=new[]{Frame(0x01920001,40),Frame(0x01930001,41),
            PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,35,42,LocalEntryTests.Position(500,250)),
            Frame(0x01940001,43),Frame(0x01950001,44)};
        await CounterTests.Write(socket,frames.SelectMany(frame=>frame).ToArray());
        await ReadPacedPickup(socket,id,40,402,17);await ReadPacedPickup(socket,id,41,403,34);
        await ReadPacedPickup(socket,id,43,404,51);await ReadPacedPickup(socket,id,44,405,68);await Barrier(socket,45);
        Check.True(f.Character.Revision-revision>=2,"The position barrier must separate pickup commits");
        Check.Equal(68L,f.Assets.Gold);Check.Equal(0,f.Run.GroundDrops.Count);
        var room=f.Run.Room!;
        Check.True(f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,room,0x01920001)].Revision
            <f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,room,0x01940001)].Revision,
            "Pickups separated by a position frame must belong to different commits");
        foreach(ushort sequence in new ushort[]{40,41,43,44})
            Check.Equal(1,f.Sink.Traces.Count(trace=>trace.Outcome=="DispatchCompleted"&&trace.Class==1&&trace.Opcode==43&&trace.Payload?.Sequence==sequence));
    }
    private sealed class BatchCarryPolicy(long gold,long weight) : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>gold;
        public long ItemWeight(uint template)=>weight;
    }
    private static async Task PickupBatchLimits()
    {
        foreach(string limit in new[]{"weight","capacity","gold"})
        {
            await using var f=await Fixture.Create();
            ushort id;
            if(limit=="capacity")
                id=await SeedSealInventory(f,(_,assets)=>
                {
                    var occupied=LocalItemRules.All(assets).Where(row=>row.Location==0).Select(row=>row.Slot).ToHashSet();
                    int free=Enumerable.Range(LocalItemRules.BagFirstSlot(Equipment),
                        LocalItemRules.BagLastSlot(Equipment,assets)-LocalItemRules.BagFirstSlot(Equipment)+1)
                        .Count(slot=>!occupied.Contains((ushort)slot));
                    return free==0?[]:[new LocalAssetGrant(Equipment,(uint)free,new(123456789,45))];
                });
            else
            {
                using var create=await f.Open();await LocalEntryTests.List(create);id=await LocalEntryTests.Create(create,"BATCHLIMIT",2);
                create.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            }
            f.Store.BindAssetCarryPolicy(new BatchCarryPolicy(limit=="gold"?10:100,limit=="weight"?long.MaxValue/1000:0));
            using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            await Kill(socket,Death(402,id),20,10);await Kill(socket,Death(403,id),21,20);
            var before=f.Assets;long revision=f.Character.Revision;
            uint rejected=limit=="gold"?0x01930001U:0x01920001U,accepted=limit=="gold"?0x01920001U:0x01930001U;
            var result=(LocalDungeonPickupBatchOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupBatchCommand(
                [BatchPickup(rejected),BatchPickup(accepted)]),f.Token)).Outcome!;
            Check.Equal(LocalDungeonPickupStatus.Rejected,result.Items[0].Result);
            Check.True(result.Items[0].Reason!.Contains(limit=="capacity"?"full":limit,StringComparison.OrdinalIgnoreCase));
            Check.Equal(LocalDungeonPickupStatus.Accepted,result.Items[1].Result);Check.Equal(revision+1,f.Character.Revision);
            Check.True(f.Run.GroundDrops.ContainsKey(rejected));Check.True(!f.Run.GroundDrops.ContainsKey(accepted));
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,rejected)));
            Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,accepted)));
            Check.Equal(before.Receipts.Count+1,f.Assets.Receipts.Count);
            if(limit=="gold")
            {Check.Equal(0L,f.Assets.Gold);Check.Equal(1,f.Assets.Items.Length);}
            else
            {
                Check.Equal(17L,f.Assets.Gold);Check.Equal(before.Items.Length,f.Assets.Items.Length);
                foreach(var row in before.Items)Check.True(f.Assets.Items.Any(after=>LocalItemRules.Same(row,after)));
            }
            var cold=await f.ColdStoreAsync();var stored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
            Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(stored,f.Token)));
        }
    }
    private static async Task PickupBatchDelivery(bool unknown)
    {
        await using var f=await Fixture.Create(1,dropCatalog:new BatchDrops());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BATCHSEND",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);await Kill(socket,Death(402,id),20,10);
        var owner=f.Owner;var before=owner.Snapshot;long revision=f.Character.Revision;
        var packets=Enumerable.Range(1,6).Select(index=>PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,(ushort)(70+index),BatchPickup(0x01920000U+(uint)index).CompleteBody.AsSpan()),
            TransportKind.Game,PacketDirection.ClientToServer)).ToArray();
        var handler=LocalDungeonDropsModule.Routes([]).Single().Value;
        var sent=new List<WirePacket>();var sendError=new IOException("Synthetic committed batch pickup projection failure");bool fail=!unknown;
        RouteContext Context()=>new(owner,(raw,_)=>
        {
            if(fail&&sent.Count==1)throw sendError;
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask)
        {DungeonPickups=new(()=>ValueTask.FromResult<IReadOnlyList<WirePacket>>(packets),(_,project)=>project())};
        f.Faults.LoseNextCommit=unknown;Exception? caught=null;
        try{await handler.HandleAsync(packets[0],Context(),f.Token);}catch(Exception error){caught=error;}
        if(unknown)
        {
            Check.True(ReferenceEquals(f.Faults.Error,caught));Check.Equal(0,sent.Count);
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));
            Check.True(owner.UncertainCommit.Command is LocalDungeonPickupBatchCommand {Items.Length:6});
            Check.True(ReferenceEquals(before.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(before.Get<LocalAssetsSnapshot>(),owner.Snapshot.Get<LocalAssetsSnapshot>()));
            Check.Equal(6,owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.Count);
        }
        else
        {
            Check.True(ReferenceEquals(sendError,caught));Check.Equal(1,sent.Count);Check.Equal((ushort)43,sent[0].Opcode);
            Check.True(owner.Snapshot.Active);Check.Equal(revision+1,f.Character.Revision);Check.Equal(0,f.Run.GroundDrops.Count);
            var committed=f.Assets;var special=f.Character.Gameplay.SpecialAssets;
            fail=false;sent.Clear();await handler.HandleAsync(packets[0],Context(),f.Token);
            Check.Equal(revision+1,f.Character.Revision);Check.True(LocalItemRules.SameAssets(committed,f.Assets));
            Check.True(LocalSpecialAssetsRules.SameState(special,f.Character.Gameplay.SpecialAssets));
            Check.Equal(6,sent.Count(frame=>frame is {Class:1,Opcode:43}));
            Check.True(!sent.Any(frame=>frame is {Class:0,Opcode:39}),"Retry after a committed partial send must not repeat ground increments");
        }
        // Keep the replacement connection alive through the cold read. Closing
        // it at the end of the recovery branch releases that owner lease.
        using var reconnect=unknown?await f.Open():null;
        if(reconnect is not null)
        {await LocalEntryTests.List(reconnect,90);await SelectTown(f,reconnect,id,91);}
        Check.Equal(17L,f.Assets.Gold);Check.Equal(7,f.Assets.Receipts.Count);
        Check.Equal(4U,f.Assets.Items.Where(row=>row.Template.TemplateId==BatchDrops.Stack.TemplateId).Aggregate(0U,(sum,row)=>sum+row.Count));
        Check.Equal(2,f.Character.Gameplay.SpecialAssets.Items.Length);
        var cold=await f.ColdStoreAsync();var stored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(stored,f.Token)));
        Check.Equal(2,stored.Selected!.Gameplay.SpecialAssets.Items.Length);
    }
}
