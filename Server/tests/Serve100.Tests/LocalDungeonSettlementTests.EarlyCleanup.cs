using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task EarlyBossCleanup()
    {
        await using var f=await Seed("early-boss-cleanup",CleanupRoom(),20,CleanupQuests());
        var before=f.Assets;var character=f.Account.Selected!;
        var early=await Combat(f,Death(402,ushort.MaxValue));Check.True(early.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)f.Apply(early).Outcome!).Result);
        Check.Equal(1,f.Run.PendingBossCleanup.Count);Check.True(f.Run.DeadActors.IsEmpty);Check.True(!f.Run.DungeonCleared);
        Check.Equal(character,f.Account.Selected!);Check.Equal(before,f.Assets);
        var duplicate=await Combat(f,Death(402,ushort.MaxValue));Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)duplicate.Outcome!).Result);
        Check.True(duplicate.Outcome!.StateChanges.IsEmpty);
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue,opaque:1)),"Changed early body cannot replace original");
        var executor=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true,new NoCleanupDrops());
        CombatRejected(await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,402),f.Context,default),"Cannot drain before boss commit");
        CombatRejected(await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(System.Guid.NewGuid(),402),f.Context,default),"Old run cannot drain current report");
        await Kill(f,403);long revision=f.Assets.Revision;var progress=f.Account.Selected!.Gameplay.Progression;
        await Sql(f,"CREATE TRIGGER early_cleanup_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientBossCleanup/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='early cleanup rollback'; END IF; END");
        CombatRejected(await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,402),f.Context,default),"Cleanup rollback retains pending report");
        Check.Equal(1,f.Run.PendingBossCleanup.Count);Check.Equal(revision,f.Assets.Revision);
        await Sql(f,"DROP TRIGGER early_cleanup_fail");
        var drained=(LocalDungeonCombatOutcome)f.Apply(await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,402),f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,drained.Result);Check.Equal(0U,drained.ExperienceAward);Check.True(drained.Drops.IsEmpty);
        Check.True(f.Run.PendingBossCleanup.IsEmpty);Check.Equal(progress,f.Account.Selected!.Gameplay.Progression);
        await Cleanup(f,404);await Cleanup(f,405);Check.True(f.Run.DungeonCleared);
        var receipt=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
        Check.Equal((ushort)403,receipt.CleanupBossActor);Check.Equal(0U,receipt.ExperienceAward);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
    }
    private static async Task EarlyBossCleanupTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("early-boss-cleanup-tcp",CleanupRoom(),20,owner:owner.Id,token:deadline.Token);
        var quests=new LocalGameplayRulesTests.QuestCatalog();TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests)),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort sequence=1;
            foreach(ushort actor in new ushort[]{402,404,405})
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),sequence++);
            // Heartbeat proves deferred C39 emitted neither rejection nor a premature death notice.
            await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence++)).Body);
            Check.Equal(3,owner.Snapshot.Get<LocalDungeonState>()!.PendingBossCleanup.Count);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DeadActors.IsEmpty);Check.Equal(0,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
            await LocalEntryTests.Send(client,117,Boss().CompleteBody.ToArray(),sequence);
            Check.Bytes([1,0,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence++)).Body);
            await LocalEntryTests.Send(client,39,Death(403,f.Account.Selected!.Id).CompleteBody.ToArray(),sequence);
            Check.Bytes([147,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,37,sequence);
            foreach(ushort actor in new ushort[]{402,404,405})
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            Check.Bytes([1,1,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,sequence)).Body);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(run.DungeonCleared);Check.True(run.PendingBossCleanup.IsEmpty);Check.Equal(4,run.DeadActors.Count);
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var actual=await f.Store.ReadAssetsAsync(account,deadline.Token);Check.Equal(5,actual.Receipts.Count);
            foreach(ushort actor in new ushort[]{402,404,405})
            {var proof=LocalDungeonCombatRules.ReadCommittedDeath(account,actual,run,run.Room!,actor);Check.Equal(0U,proof.ExperienceAward);Check.True(proof.Drops.IsEmpty);}
        }
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
    private static async Task NonBlockingDrainAndLateSettlementCleanup()
    {
        var room=new LocalDungeonRoom(0,0,100000357,[new(109010101,100,0,false),new(109010102,100,3,true),new(109010103,100,0,false)]);
        await using var f=await Seed("nonblocking-drain-settlement",room,20);
        // Non-blocking add cleanup arrives before boss C39 -> Deferred in PendingBossCleanup.
        var deferred=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(402,ushort.MaxValue))).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Deferred,deferred.Result);
        Check.Equal(1,f.Run.PendingBossCleanup.Count);Check.True(!f.Run.DungeonCleared);
        // Boss kill immediately sets DungeonCleared=true because 402 and 404 are non-blocking.
        await Kill(f,403);
        Check.True(f.Run.DungeonCleared);Check.Equal(1,f.Run.PendingBossCleanup.Count);
        var executor=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true,new NoCleanupDrops());
        var drainedEffect=await executor.ExecuteAsync(new LocalDungeonDrainCleanupCommand(f.Run.RunId,402),f.Context,default);
        Check.True(drainedEffect.Prepared is not null,(drainedEffect.Outcome as LocalDungeonCombatOutcome)?.Reason??"Drain after DungeonCleared was rejected");
        using(var prepared=drainedEffect.Prepared!){Check.True(prepared.Commit() is null);f.Apply(prepared.Success);}
        Check.True(f.Run.PendingBossCleanup.IsEmpty&&f.Run.DeadActors.Contains(402));
        var clearReceipt=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,402);
        Check.Equal((ushort)403,clearReceipt.CleanupBossActor);Check.Equal(0U,clearReceipt.ExperienceAward);
        // Late zero-row reason7 removal for remaining non-blocking spawn 404 before and during settlement is ignored as no-op.
        byte[] lateReason7=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(lateReason7,404);
        BinaryPrimitives.WriteUInt16LittleEndian(lateReason7.AsSpan(4),ushort.MaxValue);lateReason7[68]=7;
        var lateCmd=new LocalDungeonDeathCommand(404,ushort.MaxValue,lateReason7.ToImmutableArray());
        var beforeSettlement=await Combat(f,lateCmd);
        Check.True(beforeSettlement.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)beforeSettlement.Outcome!).Result);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var inSettlement=await Combat(f,lateCmd);
        Check.True(inSettlement.Prepared is null);
        var inSettlementOutcome=(LocalDungeonCombatOutcome)inSettlement.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,inSettlementOutcome.Result);
        Check.Equal((ushort)0,inSettlementOutcome.Actor);Check.True(inSettlementOutcome.StateChanges.IsEmpty);
        // Attributed kill during settlement remains rejected.
        CombatRejected(await Combat(f,Death(404,f.Account.Selected!.Id)),"Settlement still rejects attributed kills");
    }
}
