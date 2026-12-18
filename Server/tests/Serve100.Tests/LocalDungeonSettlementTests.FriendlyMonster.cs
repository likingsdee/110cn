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
    private static async Task<Fixture> FriendlyMonsterFixture(string name,bool follows,Guid? owner=null,bool four=false)
    {
        var f=await UnattributedFixture(name,owner:owner,quests:four?new LocalGameplayRulesTests.QuestCatalog():null);
        try
        {
            var friend=new LocalDungeonMonster(107000152,34,0,false);
            var origin=new LocalDungeonRoom(0,0,900,[friend],1);
            var current=new LocalDungeonRoom(follows?(byte)1:(byte)0,0,901,
                four?[new(33,22,0),new(33,22,0),new(33,22,0),new(33,22,0)]:follows?[new(33,22,0)]:[friend,new(33,22,0)],5);
            if(!follows)origin=current;
            var boss=new LocalDungeonRoom(follows?(byte)2:(byte)1,0,902,[new(50094,22,3)],4);
            f.Run=f.Run with {Room=current,Definition=f.Run.Definition! with {Start=origin,BossX=boss.X,Rooms=follows?[origin,current,boss]:[current,boss]},
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0),(current.X,current.Y)),
                ClearedRooms=follows?ImmutableHashSet.Create(((byte)0,(byte)0)):ImmutableHashSet<(byte,byte)>.Empty};
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task FriendlyMonsterAttribution()
    {
        await using var f=await FriendlyMonsterFixture("friend-qualification",true);var run=f.Run;
        var report=UnattributedReport(403,participant:402);
        Check.Equal((ushort)402,LocalDungeonCombatRules.ReportedCompanion(run,report));
        foreach(var changed in new[]{run with {InitializedRooms=run.InitializedRooms.Remove((0,0))},run with {ActorFirst=600},run with {RunId=Guid.Empty}})
            Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(changed,report));
        foreach(var invalid in new[]{UnattributedReport(403,participant:999),UnattributedReport(402,participant:402),
            report with {CompleteBody=report.CompleteBody.SetItem(32,0xF1)},
            report with {CompleteBody=report.CompleteBody.SetItem(35,0)},report with {CompleteBody=report.CompleteBody.SetItem(43,0)}})
            Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,invalid));
        var origin=run.Definition!.Start;var friend=origin.Monsters[0];
        foreach(var unsupported in new[]{friend with {BlocksRoom=true},friend with {Type=3},friend with {Dummy=true}})
        {
            var changed=origin with {Monsters=[unsupported]};
            Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run with {Definition=run.Definition with {Start=changed,Rooms=run.Definition.Rooms.SetItem(0,changed)}},report));
        }
        // A mixed report must keep its previously selected map APC identity.
        var mixedOrigin=origin with {Companions=[new(65006,34,5,0)]};
        var mixed=run with {Definition=run.Definition with {Start=mixedOrigin,Rooms=run.Definition.Rooms.SetItem(0,mixedOrigin)}};
        byte[] body=new byte[102];report.CompleteBody.AsSpan(0,45).CopyTo(body);report.CompleteBody.AsSpan()[45..].CopyTo(body.AsSpan(59));
        body[30]=2;BinaryPrimitives.WriteUInt32LittleEndian(body,404);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(45),0xF111);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(47),403);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(49),1);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(57),1);
        Check.Equal((ushort)403,LocalDungeonCombatRules.ReportedCompanion(mixed,new(404,ushort.MaxValue,body.ToImmutableArray())));
        CombatRejected(await Combat(f,report,enabled:false),"Delegation disabled");
        f.Run=run with {Owner=Guid.NewGuid()};CombatRejected(await Combat(f,report),"Stale owner");
    }
    private static async Task FriendlyMonsterDeaths()
    {
        foreach(bool follows in new[]{false,true})
        {
            await using var f=await FriendlyMonsterFixture("friend-death-"+follows,follows);var report=UnattributedReport(403,participant:402);
            var before=f.Account;var run=f.Run;
            await Sql(f,"CREATE TRIGGER friend_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%CompanionActor%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='friend rollback'; END IF; END");
            CombatRejected(await Combat(f,report),"Friend death SQL rollback");Check.True(ReferenceEquals(run,f.Run));
            Check.True((await f.Store.ReadAssetsAsync(before,default)).Receipts.IsEmpty);await Sql(f,"DROP TRIGGER friend_fail");
            var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted,result.Result);Check.Equal(LocalDungeonCombatRules.CompanionVersion,result.ProvenanceVersion);
            Check.Equal(20U,result.ExperienceAward);Check.Equal(40UL,f.Account.Selected!.Gameplay.Progression.Experience);
            Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[100].Remaining[0]);Check.True(f.Run.ClearedRooms.Contains((run.Room!.X,0)));
            Check.Equal(902U,LocalDungeonNavigation.Destination(f.Run,(byte)(run.Room.X+1),0).MapId);
            var cold=await f.ColdStoreAsync();var account=await cold.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);var key=LocalDungeonCombatRules.DeathKey(run,run.Room,403);
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(assets.Receipts[key].Input)!;
            Check.Equal((ushort)402,input.CompanionActor);Check.Bytes(report.CompleteBody.ToArray(),Convert.FromBase64String(input.Body));
            Check.Equal(20U,LocalDungeonCombatRules.ReadCommittedDeath(account,assets,f.Run,run.Room,403).ExperienceAward);
            var terminal=LocalQuestsRules.RequireCompletedTownTerminal(account.Selected!,assets,f.Quests.Get(103)!,f.Quests,account);
            Check.Equal(run.RunId,terminal.RunId);
            var replay=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,report)).Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(0U,replay.ExperienceAward);
            Check.Equal(account.Selected!.Revision,f.Account.Selected!.Revision);
            CombatRejected(await Combat(f,report with {CompleteBody=report.CompleteBody.SetItem(87,1)}),"Changed death body");
            if(follows)Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(account,assets,
                f.Run with {InitializedRooms=f.Run.InitializedRooms.Remove((0,0))},run.Room,403));
        }
    }
    private static async Task FriendlyMonsterTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await FriendlyMonsterFixture("friend-tcp",true,owner.Id,true);
        var follower=new LocalGmApcSpawn(600,1212,43,LocalGmApcFaction.Friendly,0,0,900,new('A',64));
        f.Run=f.Run with {GmApcs=[follower,follower with {Actor=601},
            follower with {Actor=602,Faction=LocalGmApcFaction.Enemy},follower with {Actor=603,Faction=LocalGmApcFaction.Neutral}],
            DeadActors=f.Run.DeadActors.Add(601)};
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),f.Quests)),f.Quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(f.Run.Definition!),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())),true);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort sequence=1;
            foreach(ushort actor in new ushort[]{403,404,405,406})
            {
                var body=UnattributedReport(actor,participant:402).CompleteBody.ToArray();
                await LocalEntryTests.Send(client,39,body,sequence);
                await LocalEntryTests.ReadExpected(client,0,38,sequence);await LocalEntryTests.ReadExpected(client,0,37,sequence++);
                await LocalEntryTests.Send(client,39,body,sequence);await LocalEntryTests.ReadExpected(client,0,38,sequence++);
                await LocalEntryTests.Send(client,120,[],sequence);await LocalEntryTests.ReadExpected(client,1,120,sequence++);
            }
            var run=owner.Snapshot.Get<LocalDungeonState>()!;Check.True(run.ClearedRooms.Contains((1,0)));Check.True(!run.DeadActors.Contains(402));
            var actual=owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(100UL,actual.Selected!.Gameplay.Progression.Experience);
            var move=new byte[100];move[0]=2;await LocalEntryTests.Send(client,45,move,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,45,sequence)).Body);
            var start=await LocalEntryTests.ReadExpected(client,0,29,sequence);Check.Equal((byte)2,start.Body[0]);
            await LocalEntryTests.ReadExpected(client,0,36,sequence);
            Check.Equal((byte)2,owner.Snapshot.Get<LocalDungeonState>()!.Room!.X);
            Check.Equal(4,(await f.Store.ReadAssetsAsync(actual,deadline.Token)).Receipts.Count);
            sequence++;
            await LocalEntryTests.Send(client,37,new byte[8],sequence);
            foreach(var (cls,opcode) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                await LocalEntryTests.ReadExpected(client,cls,opcode,sequence);
            Check.Bytes(Convert.FromHexString("415043315802BC0400002B000200"),
                (await LocalEntryTests.ReadExpected(client,0,0x7F42,sequence)).Body);
            sequence++;
            await LocalEntryTests.Send(client,37,new byte[8],sequence);
            await LocalEntryTests.ReadExpected(client,1,37,sequence);
            Check.Bytes(Convert.FromHexString("415043315802BC0400002B000200"),
                (await LocalEntryTests.ReadExpected(client,0,0x7F42,sequence)).Body);
            sequence++;
            await LocalEntryTests.Send(client,120,[],sequence);
            await LocalEntryTests.ReadExpected(client,1,120,sequence);
        }
        catch(Exception error){throw new InvalidDataException(string.Join("\n",sink.Traces.Where(t=>t.Outcome=="LocalDungeonCombatRejected").Select(t=>t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
