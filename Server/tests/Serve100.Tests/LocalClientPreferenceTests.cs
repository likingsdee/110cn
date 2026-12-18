using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Host;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static class LocalClientPreferenceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in LocalSkillQuickSlotSortTests.Cases())yield return test;
        yield return("Native client preference1417 and498 routes are reachable",Routes);
        yield return("Native cinematic1417 and quest reminder498 reject trailing bytes and project exact3750 bit flags",Wire);
        yield return("Native skill quick slot sort778 route reaches the skill owner",QuickSlotRoute);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        foreach(var test in NativeCompletedTownEntryTests.Cases())yield return test;
        foreach(var test in LocalSkillQuickSlotSortTests.MySqlCases())yield return test;
        yield return("Native client preferences persist atomically reject retired owners and preserve rewards",Persistence);
        yield return("Native card skip1426 stays in the current result owner and never creates reward claims",CardSkip);
        yield return("Native client preference TCP saves without ACK and loads full nonempty or empty movie replacement",Tcp);
        yield return("Native quest reminder498 cold TCP4 restores ordered four slots in legacy and opening layouts",QuestRestoreTcp);
    }
    private static async Task QuestRestoreTcp()
    {
        foreach(bool opening in new[]{false,true})
        foreach(bool tracked in new[]{true,false})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();
            var executor=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
            foreach(var entries in tracked?new ImmutableArray<ushort>[]{[3159,3158]}:new ImmutableArray<ushort>[]{[3159,3158],[]})
            {
                var save=await executor.ExecuteAsync(new LocalQuestNotificationsCommand(entries),f.Context(),default);
                using var prepared=save.Prepared;
                Check.True(save.Prepared is not null);var saved=(LocalGameplayOutcome)save.Prepared!.Success.Outcome!;
                Check.True(save.Prepared.Commit() is null);f.Account=saved.Account;f.Assets=saved.Assets!;
            }
            if(opening)
            {
                var profile=f.Account.Selected!.Gameplay with {Tutorial=new(777,new('A',64),new(38,0,450,234,5),true)};
                string json=Convert.ToHexString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile));
                await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gameplay_json=0x"+json);
            }
            var bootstrap=new PreferenceBootstrap();await using var owner=new GameSession(8,bootstrap);
            await f.Reconnect(owner.Id);
            using(var auth=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Authenticated,Selected=null},false,default))
            {auth.Commit();f.Account=auth.Proposed;}
            bootstrap.Fixture=f;bootstrap.Executor=new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates());
            await owner.SubmitAsync(new ObserveFrameCommand("PreferenceBootstrap"));
            using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(entry.Routes()),new MemorySink(),NullLogger.Instance,()=>owner);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await LocalEntryTests.Send(socket,4,[0,0],40);
            var select=await LocalEntryTests.ReadExpected(socket,1,4,40);Check.Equal(234,select.Body.Length);
            Check.Bytes(tracked?new byte[]{0x57,0x0C,0,0,0x56,0x0C,0,0,0,0,0,0,0,0,0,0}:new byte[16],select.Body[206..222]);
            Check.Equal(opening?(byte)39:(byte)38,select.Body[222]);
            await LocalEntryTests.ReadExpected(socket,0,1378,40);await server.StopAsync();
        }
    }
    private static async Task Tcp()
    {
        foreach(bool skipped in new[]{true,false})
        {
            var bootstrap=new PreferenceBootstrap();await using var owner=new GameSession(8,bootstrap);
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
            using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
            {select.Commit();f.Account=select.Proposed;}
            bootstrap.Fixture=f;
            bootstrap.Executor=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(),new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates()));
            await owner.SubmitAsync(new ObserveFrameCommand("PreferenceBootstrap"));
            using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);var sink=new MemorySink();
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                new RouteRegistry(LocalSkillsModule.Routes(entry.Routes())),sink,NullLogger.Instance,()=>owner);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            if(skipped)await LocalEntryTests.Send(socket,1417,[0xF4,0x13],20);
            await LocalEntryTests.Send(socket,498,[1,0x56,0x0C,0,0],21);
            await LocalEntryTests.Send(socket,1715,new byte[17],22);
            await LocalEntryTests.ReadExpected(socket,1,1715,22);
            Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.QuestNotifications!.Value.SequenceEqual(new ushort[]{3158}));
            Check.True(!sink.Traces.Any(trace=>trace.Outcome=="Sent"&&trace.Class==1&&trace.Opcode is 1417 or 498));
            await LocalEntryTests.Send(socket,120,[],23);
            WirePacket? flags=null;
            for(int i=0;i<40;i++)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Opcode==1352){flags=packet;break;}
            }
            Check.True(flags is not null);Check.Equal((ushort)23,flags!.Sequence);
            var expected=new byte[3754];expected[0]=0xA6;expected[1]=0x0E;if(skipped)expected[4+5108/8]=16;
            Check.Bytes(expected,flags.Body);
            await LocalEntryTests.ReadExpected(socket,0,19,23);
            await server.StopAsync();
        }
    }
    private sealed record PreferenceSeed(QuestCinematicTests.Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];}
    private sealed class PreferenceBootstrap : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public ICommandExecutor Executor {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PreferenceBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("PreferenceBootstrap",new PreferenceSeed(Fixture)))
                :Executor.ExecuteAsync(command,context,token);
    }
    private static async Task CardSkip()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var account=f.Account;var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,
            LocalDungeonPhase.Ready,0,[]){RunId=Guid.NewGuid(),DungeonCleared=true};
        var settlement=new LocalDungeonSettlementState(account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId,402,ResultSent:true);
        var executor=new LocalDungeonSettlementExecutor(f.EntryStore,f.AssetsStore,new FoundationExecutor());
        string facts=await f.ReadFactsAsync();
        var outcome=await Observe(settlement);
        Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved,outcome.Result);Check.True(outcome.Apply);
        Check.True(outcome.Settlement!.CardSkipReported);Check.True(outcome.Assets is null);Check.True(outcome.Receipt is null);
        Check.True(outcome.StateChanges.Length==1&&outcome.StateChanges[0] is LocalDungeonSettlementState);
        Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved,(await Observe(outcome.Settlement)).Result);
        Check.True(!(await Observe(outcome.Settlement)).Apply);
        Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Observe(settlement with {ResultSent=false})).Result);
        Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,(await Observe(settlement with {RunId=Guid.NewGuid()})).Result);
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Observe(settlement)).Result);
        async Task<LocalDungeonSettlementOutcome> Observe(LocalDungeonSettlementState state)
        {
            var snapshot=new SessionSnapshot(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),f.Assets)
                .Add(typeof(LocalDungeonState),run).Add(typeof(LocalDungeonSettlementState),state));
            var effect=await executor.ExecuteAsync(new LocalDungeonCardSkipCommand(),new(account.OwnerGuid,snapshot),default);
            Check.True(effect.Prepared is null);return (LocalDungeonSettlementOutcome)effect.Outcome!;
        }
    }
    private static async Task Persistence()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var executor=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        var before=f.Account;var assets=f.Assets;
        var first=await executor.ExecuteAsync(new LocalCinematicSkipCommand(5108),f.Context(),default);
        Check.True(first.Prepared is not null);
        first.Prepared!.Dispose();
        Check.True((await f.EntryStore.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default)).Selected!.Gameplay.SkippedCinematics is null);
        await Apply(new LocalCinematicSkipCommand(5108),LocalGameplayStatus.ClientPreferenceSaved);
        long revision=f.Account.Selected!.Revision;
        await Apply(new LocalCinematicSkipCommand(5108),LocalGameplayStatus.Unchanged);
        Check.Equal(revision,f.Account.Selected!.Revision);
        await Apply(new LocalQuestNotificationsCommand([3158,3159]),LocalGameplayStatus.ClientPreferenceSaved);
        Check.Equal(assets.Gold,f.Assets.Gold);Check.Equal(assets.Cera,f.Assets.Cera);
        Check.True(assets.Items.SequenceEqual(f.Assets.Items));Check.True(assets.Receipts.SequenceEqual(f.Assets.Receipts));
        var stale=f.Account;var staleAssets=f.Assets;string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_client_preferences BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='client preference prepare failure';
                END IF;
            END
            """);
        await Apply(new LocalCinematicSkipCommand(5109),LocalGameplayStatus.PersistenceFailure);
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_client_preferences");
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.SkippedCinematics!.Value.SequenceEqual(new ushort[]{5108}));
        Check.True(f.Account.Selected!.Gameplay.QuestNotifications!.Value.SequenceEqual(new ushort[]{3158,3159}));
        var staleContext=new CommandContext(stale.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),stale).Add(typeof(LocalAssetsSnapshot),staleAssets)));
        var retired=await executor.ExecuteAsync(new LocalCinematicSkipCommand(5109),staleContext,default);
        Check.True(retired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)retired.Outcome!).Result);
        await Apply(new LocalQuestNotificationsCommand([]),LocalGameplayStatus.ClientPreferenceSaved);
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.QuestNotifications!.Value.IsEmpty);

        async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);
            var outcome=(LocalGameplayOutcome)publication.Outcome!;Check.Equal(expected,outcome.Result);
            if(expected==LocalGameplayStatus.Unchanged)Check.True(prepared is null);
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        }
    }
    private static Task Routes()
    {
        using var entry=new LocalEntryModule(null!,[],()=>10019);
        foreach(ushort opcode in new ushort[]{1417,498})
            Check.True(entry.Routes().Any(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}&&route.Key.Opcode==opcode),$"Native client preference route {opcode} is missing");
        Check.True(LocalDungeonSettlementModule.Routes([]).Any(route=>route.Key.Opcode==1426));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmpty([0]));
        return Task.CompletedTask;
    }
    private static Task QuickSlotRoute()
    {
        Check.True(LocalSkillsModule.Routes([]).Any(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:778}),
            "Native skill quick-slot sort route778 is missing");
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        // Independent vectors from the matched writers, not an encoder round trip.
        Check.Equal((ushort)5108,LocalClientPreferencePackets.ReadCinematicSkip([0xF4,0x13]));
        foreach(var body in new[]{Array.Empty<byte>(),new byte[]{1},new byte[]{1,0,0},new byte[]{0x30,0x75}})
            Check.Throws<ProtocolException>(()=>LocalClientPreferencePackets.ReadCinematicSkip(body));
        Check.True(LocalClientPreferencePackets.ReadQuestNotifications([2,0x56,0x0C,0,0,0x57,0x0C,0,0]).SequenceEqual(new ushort[]{3158,3159}));
        Check.Equal(0,LocalClientPreferencePackets.ReadQuestNotifications([0]).Length);
        foreach(var body in new[]{new byte[]{1},new byte[]{0,0},new byte[]{5},new byte[]{1,0x30,0x75,0,0},new byte[]{2,1,0,0,0,1,0,0,0}})
            Check.Throws<ProtocolException>(()=>LocalClientPreferencePackets.ReadQuestNotifications(body));
        var flags=LocalClientPreferencePackets.CinematicFlags([0,7,8,5108,29999]);
        Check.Equal(3754,flags.Length);Check.Bytes([0xA6,0x0E,0,0],flags[..4]);
        Check.Equal((byte)129,flags[4]);Check.Equal((byte)1,flags[5]);Check.Equal((byte)16,flags[4+5108/8]);Check.Equal((byte)128,flags[^1]);
        Check.Equal(5,flags.Skip(4).Sum(value=>System.Numerics.BitOperations.PopCount((uint)value)));
        var character=new LocalCharacter(1,0,"Tracked",0,1,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,0,450,234,5,0,"");
        foreach(bool opening in new[]{false,true})
        {
            var select=LocalEntryPackets.Select(LocalEntryModule.View(character),conquerorRemaining:60,nativeOpening:opening,questNotifications:new ushort[]{3159,3158});
            Check.Bytes([0x57,0x0C,0,0,0x56,0x0C,0,0,0,0,0,0,0,0,0,0],select[(206+9)..(222+9)]);
            Check.Equal(opening?(byte)0:(byte)38,select[222+9]);
        }
        return Task.CompletedTask;
    }
}
