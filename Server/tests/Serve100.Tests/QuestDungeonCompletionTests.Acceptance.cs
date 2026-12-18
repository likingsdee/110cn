using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    public static IEnumerable<(string,Func<Task>)> ActualPvfMySqlCases()
    {
        yield return("Actual quest3145 starter rewards preload and fighter claim preserves rollback replay and wear permissions",StarterReward);
        yield return("Actual quest3198 all rewards preload and light sword claim rolls back replays and equips with skill",CaptiveReward);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual readonly3178 mainline follows3177 and targets a different map from the completed57934 room",()=>
        {
            using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
                Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
            var quests=new LocalQuestCatalog(provider);Check.Equal(2,quests.Prepare([3177,3178]));
            var next=quests.Get(3178)!;
            Check.True(next is {Grade:"epic",Parent:0,Kind:LocalQuestKind.ClearMap,UnsupportedReason:null});
            Check.True(next.Required.Any(group=>group.Contains((ushort)3177)));
            Check.True(next.Data[0]!=57934);Check.Equal(57934,quests.Get(3177)!.Data[0]);
            return Task.CompletedTask;
        });
    }
    // Synthetic successor: the old run has map76126, while this task needs a new maze.
    private static LocalQuestDefinition NextMainline=>Objective with
        {Id=3178,Grade="epic",Data=[76127],Required=[[3145]],Hash=new('F',64)};

    private static async Task MainlineAcceptance()
    {
        await using var f=await Fixture.Create("mainline");
        var next=NextMainline;
        var npc=f.Catalog.Get(3150)!;
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(Objective,next,npc);
        Rejected(await f.Execute(new LocalQuestAcceptCommand(next.Id)));
        await f.Kill();
        // A clear room alone does not satisfy the prerequisite claim.
        Rejected(await f.Execute(new LocalQuestAcceptCommand(next.Id)));
        f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3145))));
        var account=f.Account;var assets=f.Assets;var run=f.Run;
        foreach(var invalid in new[] {run with {Phase=LocalDungeonPhase.Loading},run with {RunId=Guid.Empty},
            run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=2},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
            run with {Death=new(0,0,0,1,"synthetic-death")}})
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(next.Id),f.Context(run:invalid),default));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestAcceptCommand(next.Id),f.Context(recovery:
            new(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId)),default));
        foreach(var invalid in new[] {next with {MinimumLevel=100},next with {Grade="normal"},
            next with {Parent=3145},next with {UnsupportedReason="unsupported synthetic target"}})
        {
            f.Catalog=new LocalGameplayRulesTests.QuestCatalog(Objective,invalid,npc);
            Rejected(await f.Execute(new LocalQuestAcceptCommand(next.Id)));
        }
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(Objective,next,npc);
        var cancelled=await f.Execute(new LocalQuestAcceptCommand(next.Id));
        Check.True(cancelled.Prepared is not null);cancelled.Prepared!.Dispose();
        await Sql(f.Database,"CREATE TRIGGER quest_accept_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic accept rollback'");
        try{Rejected(await f.Execute(new LocalQuestAcceptCommand(next.Id)),LocalGameplayStatus.PersistenceFailure);}
        finally{await Sql(f.Database,"DROP TRIGGER quest_accept_failure");}
        await f.Reload();Check.Equal(account.Selected!.Revision,f.Account.Selected!.Revision);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(next.Id));
        Check.True(LocalItemRules.SameAssets(assets,f.Assets));

        var c=f.Account.Selected;
        var range=next with {Id=3181,Kind=LocalQuestKind.ReachRange,Subtype=1,
            Data=[c.Town,c.Area,c.X,c.Y,20,20],DestinationDungeons=[]};
        Check.True(LocalQuestTownRange.InRange(c,range),"Saved town coordinates deliberately match, but the player is inside a dungeon");
        LocalQuestDefinition[] successors=[next,next with {Id=3179,Data=[76126]},
            next with {Id=3180,Kind=LocalQuestKind.MeetNpc,Data=[100],DestinationDungeons=[]},
            next with {Id=12172,Grade="episode",Kind=LocalQuestKind.MeetNpc,Data=[100],DestinationDungeons=[]},range];
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog([Objective,npc,..successors]);
        foreach(var quest in successors)
        {
            var accepted=Commit(await f.Execute(new LocalQuestAcceptCommand(quest.Id)));f.Adopt(accepted);
            Check.Equal(LocalGameplayStatus.Accepted,accepted.Result);Check.Equal(1U,accepted.Remaining);
            Check.True(f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Receipts.IsEmpty);
            Rejected(await f.Execute(new LocalQuestTriggerCommand(quest.Id,0,0)));
            Rejected(await f.Execute(new LocalQuestCompleteCommand(quest.Id)));
        }
        Check.Equal(account.Selected.Revision+successors.Length,f.Account.Selected!.Revision);
        Check.Equal(account.Selected.Gameplay.Progression.Experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(assets.Items.Single().InstanceId,f.Assets.Items.Single().InstanceId);
        Check.Equal(assets.Receipts.Count,f.Assets.Receipts.Count);Check.True(ReferenceEquals(run,f.Run));
        await f.Reconnect();
        foreach(var quest in successors)
        {Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);Check.True(f.Account.Selected.Gameplay.Quests.Active[quest.Id].Receipts.IsEmpty);}
    }

    private static async Task MainlineAcceptanceTcp()
    {
        var executor=new TcpExecutor();await using var owner=new GameSession(8,executor);
        await using var f=await Fixture.Create("mainlinetcp",owner.Id);executor.Fixture=f;
        await f.Kill();f.Adopt(Commit(await f.Execute(new LocalQuestCompleteCommand(3145))));
        var c=f.Account.Selected!;
        var range=NextMainline with {Id=3181,Kind=LocalQuestKind.ReachRange,Subtype=1,
            Data=[c.Town,c.Area,c.X,c.Y,20,20],DestinationDungeons=[]};
        f.Catalog=new LocalGameplayRulesTests.QuestCatalog(Objective with {Grade="epic"},NextMainline,range,LocalQuestCatalog.Parse(3150,LocalGameplayRulesTests.MeetNpc));
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticOrderedDungeonBootstrap"));
        using var entry=new LocalEntryModule(f.Store,[],()=>0);
        var routes=new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes());
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));await server.StartAsync(deadline.Token);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        // Same native accept body as the incident; independent ACK/projection vectors.
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F006A0C"),1);
        Check.Bytes([1,0x6A,0x0C,1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,1)).Body);
        await TcpProjection(client,1,[(3150,0),(3178,1)],[3145]);
        long revision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F006A0C"),2);
        Check.Bytes([1,0x6A,0x0C,1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,2)).Body);
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F006A0C"),3);
        await LocalEntryTests.Send(client,34,Convert.FromHexString("22006A0CFFFF0100FFFF"),4);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,34,4)).Body);
        Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F006D0C"),5);
        Check.Bytes([1,0x6D,0x0C,1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,5)).Body);
        await TcpProjection(client,5,[(3150,0),(3178,1),(3181,1)],[3145]);
        // Repeated accepts for the cleared opening quest must release the native
        // pending request without registering a zero-remaining quest on the client.
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F00490C"),6);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,6)).Body);
        await LocalEntryTests.Send(client,31,Convert.FromHexString("1F00490C"),7);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(client,1,31,7)).Body);
        await server.StopAsync();await f.Reload();
        Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[3178].Remaining[0]);
        Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[3181].Remaining[0]);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3145)&&f.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3145)==1);
    }
}
