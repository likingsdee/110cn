using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropTests
{
    private static async Task OrdinaryProjection()
    {
        await using var owner=new GameSession(8,new FoundationExecutor());
        var character=new LocalCharacter(1,0,"DELTA",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC");
        var account=new LocalAccountSnapshot("local",owner.Id,1,LocalEntryPhase.TownReady,[character],character);
        var template=new LocalItemTemplate(420001,LocalItemKind.Stackable,121,176,ushort.MaxValue,3,0,1,ushort.MaxValue,new('A',64));
        ushort[] slots=[121,122];
        var rows=slots.Select((slot,index)=>new LocalItemAsset(Guid.NewGuid(),template,index==0?3U:1U,0,slot,new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray();
        var assets=new LocalAssetsSnapshot(owner.Id,1,1,1,[]){Items=rows};
        var grantRows=rows.Select(row=>new LocalAssetGrantResult(row.InstanceId,420001,0,row.Slot,1)).ToImmutableArray();
        var drop=new LocalDungeonGroundDrop(0x01920001,0,0,402,1,"SYNTHETIC",new(0,template){StackCount=2}) {SceneSlot=1};
        var outcome=new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Accepted,account,assets,LocalDungeonState.Empty,drop,grantRows[0]) {GrantedRows=grantRows};
        var sent=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,43,4,Pickup(drop.ObjectKey).CompleteBody.AsSpan()),TransportKind.Game,PacketDirection.ClientToServer);
        var before=assets with {Items=[rows[0] with {Count=2}]};
        await LocalDungeonDropsModule.ProjectPickupAsync(packet,context,outcome,default,before);
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{43,39,14}),"A first ordinary pickup still projected a complete bag after its delta");
        var delta=sent[2].Body;Check.Equal(3+2*153,delta.Length);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
        for(int i=0;i<2;i++)
        {Check.Equal(slots[i],BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3+i*153)));Check.Equal(i==0?3U:1U,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(9+i*153)));}
        sent.Clear();assets=assets with {Items=[rows[0] with {Slot=130}]};
        await LocalDungeonDropsModule.ProjectPickupAsync(packet,context,outcome with {Result=LocalDungeonPickupStatus.Replay,Assets=assets},default);
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{43,14,13}));
        var recovery=sent[2].Body;Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(recovery.AsSpan(3)));
        Check.Equal((ushort)130,BinaryPrimitives.ReadUInt16LittleEndian(recovery.AsSpan(5+2*153)));
        // Canonical pickup placement can move an unchanged full quick stack.
        // Its UID is absent from GrantedRows but the old quick slot must clear.
        var quick=template with {FirstBagSlot=65,LastBagSlot=120};
        var old=rows[0] with {Template=quick,Slot=3};
        var fresh=rows[1] with {Template=quick,Slot=66};
        before=assets with {Items=[old]};assets=assets with {Items=[old with {Slot=65},fresh]};
        sent.Clear();
        await LocalDungeonDropsModule.ProjectPickupAsync(packet,context,outcome with
        {Assets=assets,Drop=drop with {Reward=new(0,quick)},Granted=new(fresh.InstanceId,420001,0,66,1),
            GrantedRows=[new(fresh.InstanceId,420001,0,66,1)]},default,before);
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{43,39,14}));
        Check.Equal((ushort)66,BinaryPrimitives.ReadUInt16LittleEndian(sent[1].Body.AsSpan(16)));
        var quickDelta=sent[2].Body;Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(quickDelta.AsSpan(1)));
        var quickRows=Enumerable.Range(0,3).ToDictionary(i=>BinaryPrimitives.ReadUInt16LittleEndian(quickDelta.AsSpan(3+i*153)),i=>BinaryPrimitives.ReadUInt32LittleEndian(quickDelta.AsSpan(5+i*153)));
        Check.Equal(420001U,quickRows[65]);Check.Equal(420001U,quickRows[66]);Check.Equal(uint.MaxValue,quickRows[3]);
    }

    private sealed class MemoryPickupStore(LocalAccountSnapshot account,LocalAssetsSnapshot assets) : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account {get;set;}=account;
        public LocalAssetsSnapshot Assets {get;set;}=assets;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>PrepareGameplayChangeAsync(expected,before,expected.Selected!,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>PrepareDungeonPickupAsync(expected,before,character,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            long rev=before.Revision+1;
            var receipts=next.Receipts.ToBuilder();
            foreach(var kv in next.Receipts)
                if(!before.Receipts.ContainsKey(kv.Key))
                    receipts[kv.Key]=kv.Value with {Revision=rev};
            var proposedAssets=next with {Revision=rev,Receipts=receipts.ToImmutable()};
            var proposedAcct=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,proposedAssets);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,proposedAcct,proposedAssets));
        }
        private sealed class Write(MemoryPickupStore owner,LocalAccountSnapshot acct,LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>acct;
            public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit(){owner.Account=acct;owner.Assets=assets;}
            public void Dispose(){}
        }
    }

    private static async Task CinematicLayerPickup()
    {
        Guid ownerId=Guid.NewGuid();
        var character=new LocalCharacter(34,0,"LAYERDROP",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,1,new('A',64))
            {Revision=1,Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}};
        var account=new LocalAccountSnapshot("local",ownerId,1,LocalEntryPhase.TownReady,[character],character);
        // Mirror live 110CN dungeon 100003131 room (0,1): base map 100007595 has 2 non-blocking spawns (402..403),
        // cinematic layer 100007587 has 4 combat spawns (404..407).
        var layer=new LocalDungeonRoom(0,1,100007587,[new(109013589,110,0),new(109013590,110,0),new(109013589,110,0),new(109013589,110,0)]);
        var baseRoom=new LocalDungeonRoom(0,1,100007595,[new(109014716,110,0,false),new(109014714,110,0,false)]){CinematicLayer=layer};
        var definition=new LocalDungeonDefinition(100003131,110,0,0,1,baseRoom){Rooms=[baseRoom],ResourceHash=new('B',64)};
        var run=new LocalDungeonState(ownerId,1,34,LocalDungeonPhase.Ready,336,[100003131U],definition)
        {
            RunId=Guid.NewGuid(),
            ActorFirst=402,
            RewardLevel=110,
            Room=baseRoom,
            InCinematicLayer=true,
            DeadActors=ImmutableHashSet.Create((ushort)406,(ushort)407),
            InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)1)),
            InitializedLayers=ImmutableHashSet.Create(((byte)0,(byte)1)),
            MonsterExperienceTotals=[35065,0,0,0]
        };
        var assets=new LocalAssetsSnapshot(ownerId,1,34,1,[]);
        LocalDungeonGroundDrop SeedLayerDeath(ushort actor,uint gold)
        {
            var drops=LocalDungeonDropRules.Freeze(run,layer,actor,character.Id,[new(gold)],TimeProvider.System.GetUtcNow());
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character.Id);
            var cmd=new LocalDungeonDeathCommand(actor,character.Id,body.ToImmutableArray());
            int idx=actor-LocalDungeonNavigation.ActorBase(run with {Room=layer});
            string input=LocalDungeonCombatRules.Input(account,run,layer,actor,layer.Monsters[idx],cmd,new('E',64),35065);
            string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,35065,false,false,
                LocalDungeonCombatRules.RoomMaps(layer),0,run.MonsterExperienceTotals){Drops=drops,DropRuleHash=new('D',64)});
            assets=assets with {Receipts=assets.Receipts.SetItem(LocalDungeonCombatRules.DeathKey(run,layer,actor),
                new(LocalDungeonCombatRules.DeathKey(run,layer,actor),input,result){Revision=1})};
            return drops.Single();
        }
        var drop406=SeedLayerDeath(406,1893);
        var drop407=SeedLayerDeath(407,912);
        run=run with {GroundDrops=ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty.Add(drop406.ObjectKey,drop406).Add(drop407.ObjectKey,drop407)};
        var store=new MemoryPickupStore(account,assets);
        var executor=new LocalDungeonPickupExecutor(store,new FoundationExecutor());
        CommandContext Ctx(LocalAccountSnapshot acct,LocalAssetsSnapshot ast,LocalDungeonState r)=>new(ownerId,
            new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),acct)
                .Add(typeof(LocalAssetsSnapshot),ast)
                .Add(typeof(LocalDungeonState),r)));

        // 1) Active cinematic layer pickup succeeds via batch executor (110CN primary path).
        var eff1=await executor.ExecuteAsync(new LocalDungeonPickupBatchCommand([Pickup(drop406.ObjectKey)]),Ctx(account,assets,run),default);
        if(eff1.Prepared is null)throw new InvalidOperationException($"Cinematic layer pickup must prepare a commit: {(eff1.Outcome as LocalDungeonPickupBatchOutcome)?.Items.Single().Reason}");
        using(eff1.Prepared)
        {
            Check.True(eff1.Prepared.Commit() is null);
            var batch=(LocalDungeonPickupBatchOutcome)eff1.Prepared.Success.Outcome!;
            Check.Equal(LocalDungeonPickupStatus.Accepted,batch.Items.Single().Result);
            Check.Equal(1893L,batch.Assets!.Gold);
            account=batch.Account;assets=batch.Assets!;run=batch.Run;
        }

        // 2) Returning to the base room at the same (X,Y) still resolves the loaded layer drop.
        var returnedRun=run with {InCinematicLayer=false};
        var eff2=await executor.ExecuteAsync(new LocalDungeonPickupBatchCommand([Pickup(drop407.ObjectKey)]),Ctx(account,assets,returnedRun),default);
        if(eff2.Prepared is null)throw new InvalidOperationException($"Same-room base return must still resolve loaded layer drop: {(eff2.Outcome as LocalDungeonPickupBatchOutcome)?.Items.Single().Reason}");
        using(eff2.Prepared)
        {
            Check.True(eff2.Prepared.Commit() is null);
            var batch=(LocalDungeonPickupBatchOutcome)eff2.Prepared.Success.Outcome!;
            Check.Equal(LocalDungeonPickupStatus.Accepted,batch.Items.Single().Result);
            Check.Equal(2805L,batch.Assets!.Gold);
        }

        // 3) Unloaded layer (InitializedLayers empty) must reject the layer actor drop.
        var unloadedRun=run with {InCinematicLayer=false,InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty};
        var eff3=await executor.ExecuteAsync(new LocalDungeonPickupBatchCommand([Pickup(drop407.ObjectKey)]),Ctx(account,assets,unloadedRun),default);
        Check.True(eff3.Prepared is null);
        Check.Equal(LocalDungeonPickupStatus.Rejected,((LocalDungeonPickupBatchOutcome)eff3.Outcome!).Items.Single().Result);
    }
}
