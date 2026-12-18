using System.Buffers.Binary;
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
    private static LocalDungeonDeathCommand UnattributedReport(ushort actor,byte reason=0,ushort participant=0)
    {
        var report=Death(actor,ushort.MaxValue);
        if(participant==0)return report with {CompleteBody=report.CompleteBody.SetItem(68,reason)};
        var body=new byte[88];report.CompleteBody.AsSpan(0,31).CopyTo(body);
        report.CompleteBody.AsSpan()[31..].CopyTo(body.AsSpan(45));body[30]=1;body[82]=reason;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31),0x0211);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),participant);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35),53);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43),2);
        return report with {CompleteBody=body.ToImmutableArray()};
    }
    private static async Task<Fixture> UnattributedFixture(string name,uint map=901,Guid? owner=null,ILocalQuestCatalog? quests=null)
    {
        var room=new LocalDungeonRoom(0,0,map,[new(34,22,0),new(33,22,0)],1);
        if(quests is null)
        {
            var source=CleanupQuests();
            var hunt=source.Get(100)! with {Data=[3,-1,33,1],Hash=new('E',64)};
            var terminal=source.Get(101)! with {Parent=103,Hash=new('D',64),DestinationDungeons=[3]};
            var parent=terminal with {Id=103,Parent=0,Kind=LocalQuestKind.QuestClear,Subtype=2,Data=[101],Children=[101],Hash=new('C',64)};
            quests=new LocalGameplayRulesTests.QuestCatalog(hunt,terminal,parent);
        }
        var f=await Seed(name,room,20,quests,owner);
        try
        {
            var boss=new LocalDungeonRoom(1,0,map+1,[new(50094,22,3)],4);
            f.Run=f.Run with {Definition=f.Run.Definition! with {BossX=1,Rooms=[room,boss]}};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task UnattributedDeath()
    {
        // Synthetic rooms use different IDs; the policy is not a map/template allowlist.
        foreach(uint map in new uint[]{901,58614,1501})
        {
            await using var f=await UnattributedFixture("unattributed-"+map,map);
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(f.Run,1,0));
            await Kill(f,402);var before=f.Account.Selected!;long revision=before.Revision;
            var report=UnattributedReport(403,participant:map==901?(ushort)402:(ushort)0);
            f.Run=f.Run with {NextGroundSlot=ushort.MaxValue+1};
            var effect=await Combat(f,report,drops:new NoCleanupDrops());
            Check.True(effect.Prepared is not null);Check.True(!f.Run.DeadActors.Contains(403));
            var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);Check.Equal(LocalDungeonCombatRules.UnattributedVersion,outcome.ProvenanceVersion);
            Check.Equal(0U,outcome.ExperienceAward);Check.True(outcome.Drops.IsEmpty);Check.True(!f.Run.DungeonCleared);
            Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal(before.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);
            Check.True(f.Run.ClearedRooms.Contains((0,0)));Check.Equal(map+1,LocalDungeonNavigation.Destination(f.Run,1,0).MapId);
            Check.Equal(1U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
            Check.True(f.Account.Selected.Gameplay.Quests.Active[100].Remaining[0]>0);
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);
            var proof=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,f.Run,f.Run.Room!,403);
            Check.True(proof.UnattributedDeath);Check.True(proof.RoomCleared);Check.True(proof.QuestDrop is null);Check.True(proof.MaterialPolicy is null);
            string key=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,403);
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[key].Input)!;
            Check.Bytes(report.CompleteBody.ToArray(),Convert.FromBase64String(input.Body));
            if(map==901)
            {
                var historical=LocalQuestsRules.RequireCompletedTownTerminal(account.Selected!,assets,f.Quests.Get(103)!,f.Quests,account);
                Check.Equal(f.Run.RunId,historical.RunId);Check.Equal((ushort)101,historical.Terminal!.Id);
            }
            f.Account=account;f.Assets=assets;revision=account.Selected!.Revision;
            var replay=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(revision,f.Account.Selected!.Revision);
            var altered=report with {CompleteBody=report.CompleteBody.SetItem(report.CompleteBody.Length-1,1)};
            CombatRejected(await Combat(f,altered),"Changed report after committed death");
            var original=f.Assets.Receipts;
            if(map==901)
            {
                var forgedInput=input with {Body=Convert.ToBase64String(UnattributedReport(403,participant:999).CompleteBody.AsSpan())};
                await SaveReceipts(f,original.SetItem(key,original[key] with {Input=JsonSerializer.Serialize(forgedInput)}));
                var badSource=await cold.ReadAssetsAsync(account,default);
                Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,badSource,f.Run,f.Run.Room!,403));
                await SaveReceipts(f,original);
            }
            var forged=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(original[key].Result)! with {ExperienceAward=1};
            await SaveReceipts(f,original.SetItem(key,original[key] with {Result=JsonSerializer.Serialize(forged)}));
            var tampered=await cold.ReadAssetsAsync(account,default);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,tampered,f.Run,f.Run.Room!,403));
            await SaveReceipts(f,original);
        }
    }
    private static async Task UnattributedDeathFailures()
    {
        await using var f=await UnattributedFixture("unattributed-fail");var run=f.Run;var account=f.Account;
        var enemy=UnattributedReport(402,participant:403);
        foreach(var invalid in new[]{UnattributedReport(402,participant:402),UnattributedReport(402,participant:999),
            UnattributedReport(402,reason:7,participant:403),
            enemy with {CompleteBody=enemy.CompleteBody.SetItem(32,0xF1)},
            enemy with {CompleteBody=enemy.CompleteBody.SetItem(35,0)},
            enemy with {CompleteBody=enemy.CompleteBody.SetItem(43,0)}})
            CombatRejected(await Combat(f,invalid),"Enemy statistics require another known ordinary monster and positive damage/hits");
        foreach(var source in new[]{new LocalDungeonMonster(33,22,3),new(33,22,0){Dummy=true},new(33,22,0){AiScriptIndex=0}})
        {
            var room=run.Room! with {Monsters=run.Room!.Monsters.SetItem(1,source)};
            f.Run=run with {Room=room,Definition=run.Definition! with {Start=room,Rooms=run.Definition!.Rooms.SetItem(0,room)}};
            CombatRejected(await Combat(f,enemy),"Enemy participant cannot be a boss, dummy or APC");
        }
        f.Run=run;
        foreach(byte reason in new byte[]{1,2,7,255})CombatRejected(await Combat(f,UnattributedReport(402,reason)),"Unknown/script reason");
        foreach(var report in new[]{Death(999,ushort.MaxValue),Death(402,0),Death(402,ushort.MaxValue,rows:1)})
            CombatRejected(await Combat(f,report),"Unknown actor or incomplete attribution");
        CombatRejected(await Combat(f,UnattributedReport(402),enabled:false),"Disabled delegation");
        foreach(var changed in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Owner=Guid.NewGuid()},
            run with {Epoch=run.Epoch+1},run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}})
        {f.Run=changed;CombatRejected(await Combat(f,UnattributedReport(402)),"Unloaded or stale owner");}
        f.Run=run;
        foreach(var monster in new[]{new LocalDungeonMonster(34,22,3),new(34,22,0){Dummy=true},new(34,22,0){AiScriptIndex=0}})
        {
            var room=run.Room! with {Monsters=run.Room!.Monsters.SetItem(0,monster)};
            f.Run=run with {Room=room,Definition=run.Definition! with {Start=room,Rooms=run.Definition!.Rooms.SetItem(0,room)}};
            CombatRejected(await Combat(f,UnattributedReport(402)),"Boss/dummy/APC cannot become ordinary death");
        }
        var cinematic=run.Room! with {CinematicDestroys=[new(0,105,null,new('C',64))]};
        f.Run=run with {Room=cinematic};CombatRejected(await Combat(f,UnattributedReport(402)),"Bound cinematic cannot bypass reason7/quest");f.Run=run;
        long revision=account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER unattributed_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientUnattributedDeath/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unattributed rollback'; END IF; END");
        CombatRejected(await Combat(f,enemy),"Real SQL rollback");
        Check.True(ReferenceEquals(run,f.Run));Check.True(f.Run.DeadActors.IsEmpty);Check.Equal(revision,f.Account.Selected!.Revision);
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True((await cold.ReadAssetsAsync(saved,default)).Receipts.IsEmpty);await Sql(f,"DROP TRIGGER unattributed_fail");
        var cause=new IOException("Synthetic unattributed COMMIT result lost");
        var executor=new LocalDungeonCombatExecutor(new UnknownStore(f.Store,cause),f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
        var pending=await executor.ExecuteAsync(enemy,f.Context,default);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown COMMIT swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.True(ReferenceEquals(run,f.Run));saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(revision+1,saved.Selected!.Revision);Check.Equal(account.Selected.Gameplay.Progression,saved.Selected.Gameplay.Progression);
        Check.Equal(1,(await cold.ReadAssetsAsync(saved,default)).Receipts.Count);
    }
    private static async Task UnattributedDeathTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await UnattributedFixture("unattributed-tcp",owner:owner.Id,quests:new LocalGameplayRulesTests.QuestCatalog());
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
                await LocalEntryTests.Send(client,39,UnattributedReport(actor,participant:actor==403?(ushort)402:(ushort)0).CompleteBody.ToArray(),sequence);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence++)).Body);
                // A positive heartbeat barrier detects any unwanted ACK39/EXP packets.
                await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence++)).Body);
            }
            var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(run.ClearedRooms.Contains((0,0)));Check.True(!run.DungeonCleared);
            var actual=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(20UL,actual.Selected!.Gameplay.Progression.Experience);
            var move=new byte[100];move[0]=1;await LocalEntryTests.Send(client,45,move,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
            var start=await LocalEntryTests.ReadExpected(client,0,29,sequence);Check.Equal((byte)1,start.Body[0]);Check.Equal((byte)0,start.Body[1]);
            await LocalEntryTests.ReadExpected(client,0,36,sequence++);
            var transitioned=owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal((byte)1,transitioned.Room!.X);Check.Equal(LocalDungeonPhase.Loading,transitioned.Phase);
            await LocalEntryTests.Send(client,39,UnattributedReport(402).CompleteBody.ToArray(),sequence);
            Check.Bytes([0,146,1],(await LocalEntryTests.ReadExpected(client,1,39,sequence)).Body);
            Check.Equal(2,(await f.Store.ReadAssetsAsync(actual,deadline.Token)).Receipts.Count);
        }
        catch(Exception error)
        {throw new InvalidDataException(string.Join("\n",sink.Traces.Where(t=>t.Outcome is not ("Received" or "Sending" or "Sent" or "SendEnqueued")).Select(t=>t.Outcome+": "+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
