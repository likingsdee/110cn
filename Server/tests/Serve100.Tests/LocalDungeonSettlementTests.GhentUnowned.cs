using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> GhentUnownedFixture(string name,Guid? owner=null,bool questClear=true)
    {
        // Synthetic layout, not a captured gameplay run or native combat acceptance.
        var room=new LocalDungeonRoom(0,0,100000029,[new(109009959,135,0),new(109009960,135,0)],1);
        var source=CleanupQuests();
        var hunt=source.Get(100)! with {Data=[100000002,-1,109009960,1],Hash=new('E',64)};
        var terminal=source.Get(101)! with {Parent=103,Data=[100000029],DestinationDungeons=[100000002],Hash=new('D',64)};
        var parent=terminal with {Id=103,Parent=0,Kind=LocalQuestKind.QuestClear,Subtype=2,Data=[101],Children=[101],Hash=new('C',64)};
        var quests=questClear?new LocalGameplayRulesTests.QuestCatalog(hunt,terminal,parent):new LocalGameplayRulesTests.QuestCatalog(hunt);
        var f=await Seed(name,room,20,quests,owner);
        try
        {
            var boss=new LocalDungeonRoom(1,0,100000042,[new(109009964,135,3)],4);
            f.Run=f.Run with {Gate=183,Permissions=[100000002],Definition=f.Run.Definition! with
                {Id=100000002,BossX=1,Rooms=[room,boss]}};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task GhentUnownedDeath()
    {
        await using var f=await GhentUnownedFixture("ghent-unowned");
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(f.Run,1,0));
        await Kill(f,402);
        var before=f.Account.Selected!;long revision=before.Revision;
        f.Run=f.Run with {NextGroundSlot=ushort.MaxValue+1};
        var report=Death(403,ushort.MaxValue);
        var effect=await Combat(f,report,drops:new NoCleanupDrops());
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected unowned death preparation");
        Check.True(!f.Run.DeadActors.Contains(403));
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);
        Check.Equal("TrustedLocalClientUnattributedDeath/v1",outcome.ProvenanceVersion);
        Check.Equal(0U,outcome.ExperienceAward);Check.True(outcome.Drops.IsEmpty);Check.True(!f.Run.DungeonCleared);
        Check.Equal(revision+1,f.Account.Selected!.Revision);
        Check.Equal(before.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);
        Check.Equal(1L,f.Account.Selected.Gameplay.Quests.Active[100].Remaining[0]);
        Check.True(f.Run.ClearedRooms.Contains((0,0)));
        Check.Equal(100000042U,LocalDungeonNavigation.Destination(f.Run,1,0).MapId);
        Check.Equal(1U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        var cold=await f.ColdStoreAsync();
        var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        var proof=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,f.Run,f.Run.Room!,403);
        Check.True(proof.RoomCleared);Check.Equal(0U,proof.ExperienceAward);
        Check.True(proof.Drops.IsEmpty);Check.True(proof.QuestDrop is null);Check.True(proof.MaterialPolicy is null);
        string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,403);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[key].Input)!;
        Check.Bytes(report.CompleteBody.ToArray(),Convert.FromBase64String(input.Body));
        var historical=LocalQuestsRules.RequireCompletedTownTerminal(account.Selected!,assets,f.Quests.Get(103)!,f.Quests,account);
        Check.Equal(f.Run.RunId,historical.RunId);
        f.Account=account;f.Assets=assets;revision=account.Selected!.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!).Result);
        Check.Equal(revision,f.Account.Selected!.Revision);
        CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(73,1)}),"Changed complete unowned death");
        var original=f.Assets.Receipts;
        var forged=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(original[key].Result)! with {ExperienceAward=1};
        await SaveReceipts(f,original.SetItem(key,original[key] with {Result=JsonSerializer.Serialize(forged)}));
        var tampered=await cold.ReadAssetsAsync(account,default);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,tampered,f.Run,f.Run.Room!,403));
        await SaveReceipts(f,original);
    }
    private static async Task GhentUnownedFailures()
    {
        await using var f=await GhentUnownedFixture("ghent-unowned-failure",questClear:false);
        var run=f.Run;var account=f.Account;var report=Death(402,ushort.MaxValue);
        foreach(byte reason in new byte[]{1,2,7,255})
            CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(68,reason)}),"Unrecognized removal reason");
        foreach(var bad in new[]{Death(999,ushort.MaxValue),Death(402,0),Death(402,ushort.MaxValue,rows:1)})
            CombatRejected(await Combat(f,bad),"Unknown actor or attribution");
        CombatRejected(await Combat(f,report,enabled:false),"Delegation disabled");
        foreach(var changed in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1}})
        {f.Run=changed;await CombatNoOp(f,report,"Ghent loading or stale-run acknowledgement");}
        foreach(var changed in new[]{run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},run with {Definition=run.Definition! with {BossX=0}}})
        {f.Run=changed;CombatRejected(await Combat(f,report),"Invalid ordinary loaded room");}
        foreach(var monster in new[]{new LocalDungeonMonster(109009959,135,3),new(109009959,135,0){Dummy=true},new(109009959,135,0){AiScriptIndex=0}})
        {
            f.Run=run with {Room=run.Room! with {Monsters=run.Room!.Monsters.SetItem(0,monster)}};
            CombatRejected(await Combat(f,report),"Boss dummy and hostile APC cannot be ordinary removal");
        }
        f.Run=run;long revision=account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER ghent_unowned_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientUnattributedDeath/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ghent unowned rollback'; END IF; END");
        CombatRejected(await Combat(f,report),"Actual SQL rollback");
        Check.True(ReferenceEquals(run,f.Run));Check.True(f.Run.DeadActors.IsEmpty);
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(revision,saved.Selected!.Revision);Check.True((await cold.ReadAssetsAsync(saved,default)).Receipts.IsEmpty);
        await Sql(f,"DROP TRIGGER ghent_unowned_fail");
        var cause=new IOException("Synthetic Ghent unowned COMMIT result lost");
        var executor=new LocalDungeonCombatExecutor(new UnknownStore(f.Store,cause),f.Quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
        var pending=await executor.ExecuteAsync(report,f.Context,default);
        Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown COMMIT swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.True(ReferenceEquals(run,f.Run));saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(revision+1,saved.Selected!.Revision);Check.Equal(account.Selected.Gameplay.Progression,saved.Selected.Gameplay.Progression);
        Check.Equal(1,(await cold.ReadAssetsAsync(saved,default)).Receipts.Count);
    }
    private static async Task GhentUnownedTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await GhentUnownedFixture("ghent-unowned-tcp",owner.Id,false);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(f.Run.Definition!),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())),true,new NoCleanupDrops())));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort sequence=1;
            foreach(ushort actor in new ushort[]{402,403})
            {
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),sequence);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence++)).Body);
                await LocalEntryTests.Send(client,120,[],sequence);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence++)).Body);
            }
            var current=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(current.ClearedRooms.Contains((0,0)));Check.True(!current.DungeonCleared);
            Check.Equal(20UL,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Experience);
            var move=new byte[100];move[0]=1;await LocalEntryTests.Send(client,45,move,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
            Check.Equal(100000042U,owner.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        }
        finally{client.Dispose();await server.StopAsync();}
    }
}
