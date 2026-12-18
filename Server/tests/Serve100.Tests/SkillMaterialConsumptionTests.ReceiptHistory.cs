using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SkillMaterialConsumptionTests
{
    private sealed class ReceiptCountCatalog:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Read-only counting must not plan or save rewards");
    }
    private sealed class ReceiptFlowExecutor(ICommandExecutor commerce,ICommandExecutor count):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>(command is LocalDungeonSpecialRewardCountCommand?count:commerce).ExecuteAsync(command,context,token);
    }
    private static async Task OversizedReceiptHistory()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(105));var token=deadline.Token;
        var executor=new Executor();await using var session=new GameSession(16,executor);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(session.Id);
        var store=(MySqlStateStore)f.AssetsStore;var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3037)!,10,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,token))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using(var db=await f.OpenMySqlAsync())await ReceiptReuseMeasurements.SeedOversizedHistory(db,f.Account.Selected!.Id);
        f.Assets=await store.ReadAssetsAsync(f.Account,token);
        Check.Equal(590,f.Assets.Receipts.Count);
        var room=new LocalDungeonRoom(0,0,100,[]);
        var dungeon=new LocalDungeonDefinition(10,1,0,0,0,room){ResourceHash=new('A',64)};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,0,[],dungeon)
            {RunId=Guid.NewGuid(),RewardLevel=22,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        executor.Inner=new ReceiptFlowExecutor(new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor()),
            new LocalDungeonSpecialRewardCountExecutor(store,new ReceiptCountCatalog(),new FoundationExecutor()));
        await session.SubmitAsync(new Set(f.Account,f.Assets,run),token);
        var handler=LocalCommerceModule.Routes().Single(r=>r.Key.Opcode==18).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Send(ushort seq,bool accepted=true)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,18,seq,Body(1)),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,token);
            Check.Equal((ushort)18,frames[0].Opcode);
            Check.Bytes(accepted?Convert.FromHexString("010D0000000800120708EF02100118021800"):LocalInventoryDiscardPackets.Rejected(),frames[0].Body);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        using var measurements=new ReceiptReuseMeasurements("skill-count");
        var first=await measurements.Measure("C18-first-complete-response",()=>Send(1));
        var firstAssets=f.Assets;Check.Equal(9u,LocalItemRules.All(firstAssets).Single().Count);
        var replay=await measurements.Measure("C18-immediate-replay-complete-response",()=>Send(1));
        Check.Equal(9u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(firstAssets.Revision,f.Assets.Revision);
        var second=await measurements.Measure("C18-second-complete-response",()=>Send(2));
        Check.Equal(8u,LocalItemRules.All(f.Assets).Single().Count);
        bool sharedHistory=ReferenceEquals(firstAssets.Receipts,f.Assets.Receipts);
        var moved=f.Account.Selected! with {X=(ushort)(f.Account.Selected!.X+1),Revision=f.Account.Selected.Revision+1};
        using(var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Selected=moved,Characters=[moved]},false,token))
        {write.Commit();f.Account=write.Proposed;}
        Check.True(!f.Assets.Current(f.Account));
        await session.SubmitAsync(new Set(f.Account,f.Assets,run),token);
        var stale=await measurements.Measure("C18-coordinate-revision-complete-response",()=>Send(3));
        Check.Equal(7u,LocalItemRules.All(f.Assets).Single().Count);
        var beforeRollback=f.Assets;
        await f.ExecuteMySqlAsync("CREATE TRIGGER receipt_reuse_skill_rollback BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='receipt reuse rollback'");
        ReceiptReuseMeasurements.Sample rollback;
        try{rollback=await measurements.Measure("C18-SQL-rollback-complete-response",()=>Send(4,false));}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER receipt_reuse_skill_rollback");}
        Check.True(ReferenceEquals(beforeRollback,f.Assets),"Rollback must leave the original published assets and receipt seal unchanged");
        var afterRollback=await measurements.Measure("C18-after-rollback-complete-response",()=>Send(5));
        Check.Equal(6u,LocalItemRules.All(f.Assets).Single().Count);
        var beforeCount=f.Assets;
        // An out-of-band durable generation change must defeat the owner candidate.
        await using(var db=await f.OpenMySqlAsync())
            await ReceiptReuseMeasurements.AppendExternalReceipt(db,f.Account.Selected!.Id,"synthetic-generation-change",token);
        var refreshed=await measurements.Measure("count-changed-generation-command-complete",async()=>{await session.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(),token);});
        f.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        bool publishedGeneration=f.Assets.Receipts.ContainsKey("synthetic-generation-change");
        Check.Equal(beforeCount.Revision,f.Assets.Revision);Check.Equal(beforeCount.Gold,f.Assets.Gold);
        var repeatedCount=await measurements.Measure("count-published-generation-command-complete",async()=>{await session.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(),token);});
        var afterCount=await measurements.Measure("C18-after-count-complete-response",()=>Send(6));
        Check.Equal(5u,LocalItemRules.All(f.Assets).Single().Count);
        await using var reconnected=new GameSession(8,executor);
        await f.Reconnect(reconnected.Id);
        var restored=await measurements.Measure("reconnect-cold-owner-read",async()=>{var cold=await f.ColdMySqlStoreAsync();f.Assets=await cold.ReadAssetsAsync(f.Account,token);});
        Check.Equal(5u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(591,f.Assets.Receipts.Count);
        var oldOwner=await measurements.Measure("C18-old-owner-after-reconnect-command-complete",async()=>
        {
            var effect=await executor.Inner.ExecuteAsync(new LocalSkillMaterialConsumeCommand(7,0,0,1,[new(2,367,3037,1)]),new(session.Id,session.Snapshot),token);
            Check.True(effect.Prepared is null);Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)effect.Outcome!).Result);
            Check.True(effect.Outcome!.StateChanges.IsEmpty);
        });
        Check.Equal(0,refreshed.HistoryReads);Check.Equal(1,refreshed.SuffixReads);Check.Equal(1,restored.HistoryReads);
        Check.True(sharedHistory,"A committed debit publishes the same sealed history to the next command");
        Check.True(publishedGeneration,"Read-only count must publish freshly validated history to its session");
        foreach(var sample in new[]{first,replay,second,stale,rollback,afterRollback,repeatedCount,afterCount,oldOwner})
            Check.Equal(0,sample.HistoryReads);
    }
}
