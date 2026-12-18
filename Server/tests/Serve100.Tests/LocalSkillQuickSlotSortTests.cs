using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSkillQuickSlotSortTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native skill quick slot sort778 independent28 byte vectors and5 byte ACK",Wire);
        yield return("Native skill quick slot sort778 preserves order ranks manual shortcuts points and other pages",Rules);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Native skill quick slot sort778 MySQL rollback repeat reconnect and retired owner",Persistence);
        yield return("Native skill quick slot sort778 TCP projects committed19 before exact ACK and reset contexts sync without writes",Tcp);
    }
    private static readonly byte[] Request=Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABAC443322118877665501000000000000");
    private static LocalGameplayProfile Profile()=>new([new(10,2,8),new(11,1,2),new(12,1,102),new(282,3,103),new(20,4,12)],
        new(500,91,7,0,156,156,0,100,100),LocalQuestState.Empty,true)
        {SkillStyles=new(0,new([new(10,1,5)],10,2)),DuelSkills=new([new(10,1,7)],20,3)};
    private sealed class Catalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>id==20?new(id,true,1,0,[5],[],[],[],[],[1],[],0,"SYNTHETIC")
            :new LocalGameplayRulesTests.SlotSkillsCatalog().Get(0,id);
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>Profile().Skills;
    }
    private static Task Wire()
    {
        var dto=LocalSkillQuickSlotSortPackets.Read(Request);
        Check.Bytes(Request[..13],dto.NativePrefix);Check.Equal(0x11223344,dto.NativeValue);Check.Equal(0x55667788u,dto.NativeState);
        Check.Equal((byte)1,dto.NativeMode);Check.Equal(0,dto.Parameter);Check.Equal((byte)0,dto.Context);
        Check.Bytes([1,0,0,0,0],LocalSkillQuickSlotSortPackets.Accepted());Check.Bytes([0,0,0],LocalSkillQuickSlotSortPackets.Rejected());
        foreach(var body in new[]{Request[..27],Request.Concat(new byte[]{0}).ToArray(),new byte[15]})
            Check.Throws<ProtocolException>(()=>LocalSkillQuickSlotSortPackets.Read(body));
        foreach(int at in new[]{21,27}){var body=Request.ToArray();body[at]=2;Check.Throws<ProtocolException>(()=>LocalSkillQuickSlotSortPackets.Read(body));}
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var before=Profile();var after=LocalSkillQuickSlotSort.Arrange(0,before,new Catalog(),0,0);
        // Existing displayed order11,10 is kept; unbound282 follows it. The
        // learned array and unbound passive12 keep their original identities.
        Check.True(after.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,1),new(11,1,0),new(12,1,102),new(282,3,2),new(20,4,12)}));
        Check.Equal(before.Progression,after.Progression);Check.Equal(before.SkillStyles!,after.SkillStyles!);Check.Equal(before.DuelSkills!,after.DuelSkills!);
        Check.True(ReferenceEquals(after,LocalSkillQuickSlotSort.Arrange(0,after,new Catalog(),0,0)));
        foreach(var input in new (int Parameter,byte Context)[]{(1,0),(0,1),(0,3),(0,255)})
            Check.Throws<LocalSkillRuleException>(()=>LocalSkillQuickSlotSort.Arrange(0,before,new Catalog(),input.Parameter,input.Context));
        var restricted=LocalSkillQuickSlotSort.Arrange(9,before with {Skills=[new(10,1,6),new(11,1,13),new(12,1,1)]},new Catalog(),0,0);
        Check.True(restricted.Skills.All(row=>row.Slot is not (6 or 13)));
        Check.True(restricted.Skills.Where(row=>row.Id!=12).All(row=>row.Slot<12));Check.True(restricted.Skills.Single(row=>row.Id==12).Slot>=14);
        return Task.CompletedTask;
    }
    private static async Task Persistence()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        await SeedProfile(f);
        var executor=Executor(f);string facts=await f.ReadFactsAsync();
        var abandoned=await executor.ExecuteAsync(new LocalSkillQuickSlotSortCommand(0,0),f.Context(),default);
        Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_sort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='sort failure'");
        await Apply(LocalGameplayStatus.PersistenceFailure);Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_sort");
        await Apply(LocalGameplayStatus.Slotted);long revision=f.Account.Selected!.Revision;
        await Apply(LocalGameplayStatus.Unchanged);Check.Equal(revision,f.Account.Selected!.Revision);
        string stable=await f.ReadFactsAsync();
        var duel=new CommandContext(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets)
            .Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.FreeDuel))));
        var refused=await executor.ExecuteAsync(new LocalSkillQuickSlotSortCommand(0,0),duel,default);
        Check.True(refused.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)refused.Outcome!).Result);
        foreach(byte context in new byte[]{1,3})
        {
            var sync=await executor.ExecuteAsync(new LocalSkillQuickSlotSortCommand(0,context),duel,default);
            Check.True(sync.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)sync.Outcome!).Result);
        }
        Check.Equal(stable,await f.ReadFactsAsync());
        var saved=f.Account;var savedAssets=f.Assets;
        var expected=LocalSkillQuickSlotSort.Arrange(0,Profile(),new Catalog(),0,0);
        Check.True(expected.Skills.SequenceEqual(f.Account.Selected!.Gameplay.Skills));
        Check.Equal(Profile().Progression,f.Account.Selected.Gameplay.Progression);Check.True(Profile().SkillStyles!.Other.Skills.SequenceEqual(f.Account.Selected.Gameplay.SkillStyles!.Other.Skills));
        await f.Reconnect(Guid.NewGuid());Check.True(expected.Skills.SequenceEqual(f.Account.Selected!.Gameplay.Skills));
        var stale=new CommandContext(saved.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),saved).Add(typeof(LocalAssetsSnapshot),savedAssets)));
        var retired=await executor.ExecuteAsync(new LocalSkillQuickSlotSortCommand(0,0),stale,default);
        Check.True(retired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)retired.Outcome!).Result);

        async Task Apply(LocalGameplayStatus status)
        {
            var effect=await executor.ExecuteAsync(new LocalSkillQuickSlotSortCommand(0,0),f.Context(),default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);
            var outcome=(LocalGameplayOutcome)publication.Outcome!;Check.Equal(status,outcome.Result);
            if(status==LocalGameplayStatus.Unchanged)Check.True(prepared is null);
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        }
    }
    private static LocalSkillsExecutor Executor(QuestCinematicTests.Fixture f)=>new(f.AssetsStore,new Catalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
    private static async Task SeedProfile(QuestCinematicTests.Fixture f)
    {
        // Cold fixture setup includes an existing purchased second page. It
        // must not acquire that entitlement through a generic gameplay write.
        string json=Convert.ToHexString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Profile()));
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gameplay_json=0x"+json);
        await f.Reconnect(f.Account.OwnerGuid);
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
        await SeedProfile(f);bootstrap.Fixture=f;bootstrap.Executor=Executor(f);
        await owner.SubmitAsync(new ObserveFrameCommand("QuickSlotBootstrap"));
        var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalSkillsModule.Routes([])),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,778,Request,30);
        var n=await LocalEntryTests.ReadExpected(socket,0,19,30);
        var committed=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Bytes(LocalSkillsModule.SkillsBody(committed),n.Body);
        Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,778,30)).Body);
        long revision=committed.Revision;
        await LocalEntryTests.Send(socket,778,Request,31);await LocalEntryTests.ReadExpected(socket,0,19,31);
        Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,778,31)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        foreach(byte context in new byte[]{1,3})
        {
            var request=Request.ToArray();request[26]=context;
            await LocalEntryTests.Send(socket,778,request,32);await LocalEntryTests.ReadExpected(socket,0,19,32);
            Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,778,32)).Body);
            Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        }
        var unsupported=Request.ToArray();unsupported[26]=2;
        await LocalEntryTests.Send(socket,778,unsupported,33);await LocalEntryTests.ReadExpected(socket,0,19,33);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,778,33)).Body);
        Check.True(!sink.Traces.Any(trace=>trace.Outcome=="UnsupportedOpcode"));await server.StopAsync();
    }
    private sealed record Seed(QuestCinematicTests.Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;public ICommandExecutor Executor {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"QuickSlotBootstrap"}
            ?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new Seed(Fixture))):Executor.ExecuteAsync(command,context,token);
    }
}
