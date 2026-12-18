using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class QuestSelectionRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Quest selectable reward completes atomically preserves original row indices and reconnect receipts",()=>Transaction(false));
        yield return ("Quest selectable reward native C34 TCP grants selected row and repeats without duplicate items",TcpFlow);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return ("Quest selectable reward MySQL rollback choice replay and reconnect",()=>Transaction(true));
        yield return ("Quest actual8925 gold and5928 materials selected equipment complete through MySQL",ActualResources);
    }

    private sealed class Catalog(params LocalQuestDefinition[] quests):ILocalQuestCatalog
    {
        public ImmutableArray<LocalQuestDefinition> All=>[..quests];
        public LocalQuestDefinition? Get(ushort id)=>quests.SingleOrDefault(q=>q.Id==id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }

    private static LocalQuestsExecutor Executor(QuestCinematicTests.Fixture f,Func<uint,LocalItemTemplate?> items)
        =>new(f.AssetsStore,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),items,new FoundationExecutor());

    private static async Task<LocalGameplayOutcome> Apply(QuestCinematicTests.Fixture f,LocalQuestsExecutor executor,
        SessionCommand command,LocalGameplayStatus expected)
    {
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        using var prepared=effect.Prepared;
        var published=prepared?.Success??effect;
        Check.True(prepared?.Commit() is null);
        var outcome=(LocalGameplayOutcome)published.Outcome!;
        Check.True(expected==outcome.Result,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
        if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        return outcome;
    }

    private static async Task Transaction(bool mysql)
    {
        var q=LocalQuestCatalog.Parse(6392,LocalGameplayRulesTests.MeetNpc) with
        {
            Rewards=[new(900101,2)],
            SelectionRewardRows=[new(new(900102,1),1,0),new(new(900103,3),0,0),new(new(900104,1),0,1)]
        };
        var catalog=new Catalog(q);
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog)
            :await QuestCinematicTests.Fixture.Create("SELECTION",catalog:catalog);
        var templates=Enumerable.Range(900101,4).Select(id=>new LocalItemTemplate((uint)id,LocalItemKind.Stackable,
            65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64))).ToDictionary(t=>t.TemplateId);
        var executor=Executor(f,id=>templates.GetValueOrDefault(id));
        await Apply(f,executor,new LocalQuestAcceptCommand(q.Id),LocalGameplayStatus.Accepted);
        await Apply(f,executor,new LocalQuestTriggerCommand(q.Id,0,0),LocalGameplayStatus.Progressed);
        string ready=await f.ReadFactsAsync();
        foreach(ushort invalid in new ushort[]{ushort.MaxValue,0,2,3})
        {
            await Apply(f,executor,new LocalQuestCompleteCommand(q.Id,invalid),LocalGameplayStatus.Rejected);
            Check.Equal(ready,await f.ReadFactsAsync());
        }
        var request=new LocalQuestCompleteCommand(q.Id,1);
        var discarded=await executor.ExecuteAsync(request,f.Context(),default);
        Check.True(discarded.Prepared is not null,(discarded.Outcome as LocalGameplayOutcome)?.Reason??"Selection must prepare a transaction");
        discarded.Prepared!.Dispose();Check.Equal(ready,await f.ReadFactsAsync());
        if(mysql)
            await f.ExecuteMySqlAsync("CREATE TRIGGER fail_selection BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='selection rollback'");
        else f.Sql("CREATE TRIGGER fail_selection BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'selection rollback'); END;");
        try { await Apply(f,executor,request,LocalGameplayStatus.PersistenceFailure); }
        finally { if(mysql)await f.ExecuteMySqlAsync("DROP TRIGGER fail_selection");else f.Sql("DROP TRIGGER fail_selection;"); }
        Check.Equal(ready,await f.ReadFactsAsync());
        await Apply(f,executor,request,LocalGameplayStatus.Completed);
        Check.Equal(2u,f.Assets.Items.Single(i=>i.Template.TemplateId==900101).Count);
        Check.Equal(3u,f.Assets.Items.Single(i=>i.Template.TemplateId==900103).Count);
        Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId is 900102 or 900104));
        Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(q.Id));
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(q.Id));
        Check.True(LocalQuestsRules.ChildCompletion(f.Account.Selected,f.Assets,q) is not null,
            "A selected child reward must retain a usable completion receipt for its parent");
        var changedBranch=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with
            {Progression=f.Account.Selected.Gameplay.Progression with {GrowType=1}}};
        Check.True(LocalQuestsRules.ChildCompletion(changedBranch,f.Assets,q) is not null,
            "Later class changes must not invalidate a previously claimed child reward");
        string paid=await f.ReadFactsAsync();
        var rewards=f.Assets.Items.Select(i=>(i.InstanceId,i.Template.TemplateId,i.Count)).ToArray();
        await Apply(f,executor,request,LocalGameplayStatus.Completed);
        await Apply(f,executor,new LocalQuestCompleteCommand(q.Id,2),LocalGameplayStatus.Rejected);
        Check.Equal(paid,await f.ReadFactsAsync());
        await f.Reconnect(Guid.NewGuid());
        executor=Executor(f,id=>templates.GetValueOrDefault(id));
        await Apply(f,executor,request,LocalGameplayStatus.Completed);
        Check.Equal(paid,await f.ReadFactsAsync());
        Check.True(rewards.SequenceEqual(f.Assets.Items.Select(i=>(i.InstanceId,i.Template.TemplateId,i.Count))));
    }

    private static async Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(resources);
        var rewardIds=new ushort[]{8925,5928}.SelectMany(id=>catalog.Get(id)!.Rewards
            .Concat(catalog.Get(id)!.Materials).Concat(catalog.Get(id)!.SelectionRewardRows.Select(r=>r.Item))).Select(r=>r.Template).Distinct().ToArray();
        var commerce=new LocalCommerceCatalog(resources);
        commerce.PrepareGiftBoxes(rewardIds,templates);
        templates.Prepare(rewardIds);
        foreach(ushort id in new ushort[]{8925,5928})
        {
            var q=catalog.Get(id)!;Check.True(q.UnsupportedReason is null,q.UnsupportedReason??"Unsupported actual quest");
            Check.Equal(id==8925?LocalQuestKind.MeetNpc:LocalQuestKind.Seeking,q.Kind);
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
            var c=f.Account.Selected!;
            var cleared=q.Required.SelectMany(group=>group).Distinct().ToImmutableDictionary(key=>key,_=>(byte)1);
            await f.Save(c with {Level=q.MinimumLevel,Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty with {Cleared=cleared}}});
            var executor=Executor(f,templates.Get);
            await Apply(f,executor,new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
            if(!q.Materials.IsEmpty)
            {
                await Apply(f,executor,new LocalQuestCompleteCommand(id,0),LocalGameplayStatus.Rejected);
                var grants=q.Materials.Select(m=>LocalGiftBoxRules.Grant(templates.Get(m.Template)
                    ??throw new InvalidDataException($"Actual quest material {m.Template} is not prepared"),m.Count,DateTimeOffset.UtcNow)).ToArray();
                var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants);
                using var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default);
                seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;
            }
            await Apply(f,executor,new LocalQuestTriggerCommand(id,0,0),LocalGameplayStatus.Progressed);
            ushort choice=id==5928?(ushort)0:ushort.MaxValue;
            long gold=f.Assets.Gold;
            await Apply(f,executor,new LocalQuestCompleteCommand(id,choice),LocalGameplayStatus.Completed);
            if(id==8925)Check.Equal(gold+100,f.Assets.Gold);
            else
            {
                var selected=q.SelectionRewardRows[choice].Item;
                Check.Equal(selected.Count,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==selected.Template).Count);
                Check.True(q.Materials.All(m=>!f.Assets.Items.Any(i=>i.Template.TemplateId==m.Template)));
            }
            string paid=await f.ReadFactsAsync();
            await f.Reconnect(Guid.NewGuid());
            await Apply(f,Executor(f,templates.Get),new LocalQuestCompleteCommand(id,choice),LocalGameplayStatus.Completed);
            Check.Equal(paid,await f.ReadFactsAsync());
        }
    }

    private sealed record BootstrapOutcome(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];
    }
    private sealed class Bootstrap: ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public LocalQuestsExecutor Executor {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SelectionBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SelectionBootstrap",new BootstrapOutcome(Fixture)))
                :Executor.ExecuteAsync(command,context,token);
    }
    private static async Task TcpFlow()
    {
        var q=LocalQuestCatalog.Parse(6392,LocalGameplayRulesTests.MeetNpc) with
        {SelectionRewardRows=[new(new(900102,1),1,0),new(new(900103,3),0,0)]};
        var template=new LocalItemTemplate(900103,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.Create("SELECT-TCP",owner.Id,new Catalog(q));
        var executor=Executor(f,id=>id==template.TemplateId?template:null);
        await Apply(f,executor,new LocalQuestAcceptCommand(q.Id),LocalGameplayStatus.Accepted);
        await Apply(f,executor,new LocalQuestTriggerCommand(q.Id,0,0),LocalGameplayStatus.Progressed);
        bootstrap.Fixture=f;bootstrap.Executor=executor;
        await owner.SubmitAsync(new ObserveFrameCommand("SelectionBootstrap"));
        using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),
            new MemorySink(),NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        // Independent native bodies: marker34, quest6392, original selection index, multiplier1, FFFF tail.
        await LocalEntryTests.Send(socket,34,Convert.FromHexString("2200F81800000100FFFF"),10);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,34,10)).Body);
        foreach(ushort sequence in new ushort[]{11,12})
        {
            await LocalEntryTests.Send(socket,34,Convert.FromHexString("2200F81801000100FFFF"),sequence);
            var ack=await LocalEntryTests.Read(socket);
            Check.True(ack.Class==1&&ack.Opcode==34&&ack.Sequence==sequence,
                $"C34 sequence {sequence} received {ack.Class}/{ack.Opcode} seq={ack.Sequence} body={Convert.ToHexString(ack.Body.AsSpan(0,Math.Min(20,ack.Body.Length)))}");
            Check.Bytes(Convert.FromHexString("01F8180000000000000000"),ack.Body);
            foreach(ushort opcode in new ushort[]{561,21})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            await LocalEntryTests.ReadExpected(socket,0,356,0);
            foreach(ushort opcode in new ushort[]{19,2,13,14,53,413})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            if(f.Assets.PersonalCargoCapacity>0)Check.Equal((byte)2,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
            if(f.Assets.AccountCargoCapacity>0)Check.Equal((byte)12,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
            foreach(byte list in new byte[]{47,48})Check.Equal(list,(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body[0]);
            f.Sync(owner);
            Check.Equal(3u,f.Assets.Items.Single(i=>i.Template.TemplateId==900103).Count);
            Check.Equal(3u,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Items.Single(i=>i.Template.TemplateId==900103).Count);
        }
        await server.StopAsync();
    }
}
