using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DailyQuestCycleTests
{
    private const ushort Daily=4111, Permanent=5760;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Regional daily quest preserves both region counters and rejects unknown negative selectors",RegionalGrammar);
        yield return ("Regional daily accepted combat deaths cross dungeons and claim once before the six oclock refresh",()=>RegionalCycle(false));
        yield return ("Daily quest character lifecycle with SQLite",()=>Cycle(false));
        yield return ("Daily quest legacy receipt migration and active event save",LegacyMigration);
        yield return ("Dusky Island proof 22544 turns in once per Thursday week across reconnect and legacy migration",DuskyWeekly);
        yield return ("110 town ping projects Dusky Island proof reset without an active daily quest",DuskyOnline);
        yield return ("Daily quest online heartbeat projects a committed new game day over TCP",OnlineProjection);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Siroco quest8746 actual two phase objectives retain prerequisites and daily reward",()=>
        {
            using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
                Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
            var catalog=new LocalQuestCatalog(provider);catalog.Prepare([8746,12312]);
            var quest=catalog.Get(8746)!;
            Check.True(LocalDailyQuestRules.Supported(quest),quest.UnsupportedReason??"Daily raid objective missing");
            Check.True(quest.Required.Single().SequenceEqual(new ushort[]{12312}));
            Check.True(quest.Rewards.SequenceEqual(new LocalQuestItemRequirement[]{new(490018347,1)}));
            var active=LocalQuestsRules.InitialActive(quest);
            Check.True(active.Remaining.SequenceEqual(new uint[]{2,2}));
            return Task.CompletedTask;
        });
        yield return ("Regional daily actual twelve districts and Harlem retain native objectives and reward sources",RegionalActual);
        yield return ("Regional daily actual MySQL kills rollback claims reconnect and six oclock refresh",RegionalMySqlActual);
        yield return ("Daily quest character lifecycle with MySQL",()=>Cycle(true));
        yield return ("Daily quest PVF objectives and reward sources",Actual);
    }

    private static async Task Cycle(bool mySql,LocalQuestCatalog? actual=null,LocalPvfItemTemplates? preparedItems=null)
    {
        var quest=actual?.Get(Daily)??LocalQuestCatalog.Parse(Daily,"""
            [grade]
            `[daily mission]`
            [type]
            `[seeking]`
            [int data]
            3329 10
            [/int data]
            [pre required quest]
            5760
            [/pre required quest]
            [reward type]
            `[item]`
            [reward int data]
            4732 1
            [/reward int data]
            """);
        var prerequisite=LocalQuestCatalog.Parse(Permanent,LocalGameplayRulesTests.MeetNpc);
        ILocalQuestCatalog catalog=actual is not null?actual:new LocalGameplayRulesTests.QuestCatalog(quest,prerequisite);
        var material=preparedItems?.Get(3329)??Item(3329);var reward=preparedItems?.Get(4732)??Item(4732);
        var now=new DateTimeOffset(2026,11,16,5,59,59,TimeSpan.FromHours(8));
        await using var f=mySql?await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog)
            :await QuestCinematicTests.Fixture.Create("daily",catalog:catalog);

        var c=f.Account.Selected!;
        await f.Save(c with {Level=actual is null?c.Level:(byte)100,Gameplay=c.Gameplay with
            {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(Permanent,1)}}});
        var progression=new LocalGameplayRulesTests.ProgressionCatalog();
        var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,progression,
            id=>id==reward.TemplateId?reward:null,new FoundationExecutor(),clock:()=>now);

        async Task Apply(SessionCommand command,LocalGameplayStatus status,bool writes)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            var outcome=(LocalGameplayOutcome)(prepared?.Success??effect).Outcome!;
            Check.True(status==outcome.Result,$"{command}: expected {status}, got {outcome.Result}: {outcome.Reason}");
            Check.Equal(writes,prepared is not null);
            Check.True(prepared?.Commit() is null);
            if(outcome.Apply)
            {
                f.Account=outcome.Account;f.Assets=outcome.Assets!;
                f.Replay=outcome.QuestReplay??f.Replay;
            }
        }

        async Task SeedMaterials()
        {
            var next=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],
                [new LocalAssetGrant(material,10,new(0,0))],new(),null);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }

        void Paid(long day,uint count)
        {
            string key=$"quest-daily:{quest.Id}:{day}";
            var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(f.Assets.Receipts[key].Result)!;
            Check.Equal(day,frozen.DailyDay);
            Check.Equal(quest.Hash,frozen.ObjectiveHash);
            Check.Equal(count,f.Assets.Items.Single(row=>row.Template.TemplateId==reward.TemplateId).Count);
            Check.True(f.Assets.Items.All(row=>row.Template.TemplateId!=material.TemplateId));
            Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[quest.Id]);
        }

        var accept=new LocalQuestAcceptCommand(quest.Id);
        var complete=new LocalQuestCompleteCommand(quest.Id);
        await Apply(accept,LocalGameplayStatus.Accepted,true);
        await Apply(complete,LocalGameplayStatus.Rejected,false);
        await SeedMaterials();
        await Apply(complete,LocalGameplayStatus.Completed,true);
        Paid(20261115,1);
        string before=await f.ReadFactsAsync();
        await Apply(accept,LocalGameplayStatus.Rejected,false);
        await Apply(complete,LocalGameplayStatus.Completed,false);
        Check.Equal(before,await f.ReadFactsAsync());

        now=now.AddSeconds(1);
        await Apply(accept,LocalGameplayStatus.Accepted,true);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[Permanent]);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(quest.Id));
        await SeedMaterials();
        before=await f.ReadFactsAsync();
        string failure=mySql
            ? "CREATE TRIGGER daily_reward_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='daily reward rollback'"
            : "CREATE TRIGGER daily_reward_rollback BEFORE UPDATE ON local_character_receipts BEGIN SELECT RAISE(ABORT,'daily reward rollback'); END";
        if(mySql)await f.ExecuteMySqlAsync(failure);else f.Sql(failure);
        try{await Apply(complete,LocalGameplayStatus.PersistenceFailure,false);}
        finally
        {
            if(mySql)await f.ExecuteMySqlAsync("DROP TRIGGER daily_reward_rollback");else f.Sql("DROP TRIGGER daily_reward_rollback");
        }
        Check.Equal(before,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Apply(complete,LocalGameplayStatus.Completed,true);
        Paid(20261116,2);
        Check.Equal(2,f.Assets.Receipts.Count);

        var oldOwner=f.Context();
        await f.Reconnect(Guid.NewGuid());
        Paid(20261116,2);
        var stale=await executor.ExecuteAsync(complete,oldOwner,default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);
        Check.True(stale.Prepared is null);
        now=now.AddDays(-1);
        before=await f.ReadFactsAsync();
        await Apply(accept,LocalGameplayStatus.Rejected,false);
        await Apply(complete,LocalGameplayStatus.Completed,false);
        Check.Equal(before,await f.ReadFactsAsync());

        now=now.AddDays(2);
        var login=new LocalSkillsExecutor(f.AssetsStore,new LocalGameplayRulesTests.SkillsCatalog(),progression,
            new FoundationExecutor(),()=>now,catalog);
        var refresh=await login.ExecuteAsync(new LocalGameplayInitializeCommand(),f.Context(),default);
        using(var write=refresh.Prepared!)
        {
            var initialized=(LocalGameplayOutcome)write.Success.Outcome!;
            Check.Equal(LocalGameplayStatus.Initialized,initialized.Result);
            Check.True(write.Commit() is null);
            f.Account=initialized.Account;f.Assets=initialized.Assets!;
        }
        Check.Equal(20261117L,f.Account.Selected!.Gameplay.Quests.DailyDay);
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(quest.Id));
        Check.Bytes(LocalQuestsPackets.Available(f.Account.Selected.Level,[quest.Id]),
            LocalQuestsModule.ProjectionPackets(f.Account.Selected,f.Assets,catalog).Single(p=>p.Opcode==21).Body);
        await Apply(accept,LocalGameplayStatus.Accepted,true);
        await SeedMaterials();
        await Apply(complete,LocalGameplayStatus.Completed,true);
        Paid(20261117,3);
        now=now.AddDays(1);
        await Apply(new LocalDailyQuestRefreshCommand(),LocalGameplayStatus.Initialized,true);
        await Apply(new LocalDailyQuestRefreshCommand(),LocalGameplayStatus.Unchanged,false);
        Check.Bytes(LocalQuestsPackets.Available(f.Account.Selected.Level,[quest.Id]),
            LocalQuestsModule.ProjectionPackets(f.Account.Selected,f.Assets,catalog).Single(p=>p.Opcode==21).Body);
    }

    private static LocalItemTemplate Item(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,99,0,1,ushort.MaxValue,new('A',64));

    private static async Task LegacyMigration()
    {
        const ushort eventId=8317,oldDaily=2683;
        string text=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[daily mission]",StringComparison.Ordinal);
        var daily=LocalQuestCatalog.Parse(Daily,text);
        string activityText=text+"[event]\n1\n";
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(eventId,activityText));
        var activity=LocalQuestCatalog.Parse(eventId,activityText,retainUnsupportedEligibility:true);
        var legacyDaily=LocalQuestCatalog.Parse(oldDaily,text);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(daily,activity,legacyDaily);
        await using var f=await QuestCinematicTests.Fixture.Create("daily-legacy",catalog:catalog);
        var c=f.Account.Selected!;
        var flags=c.Gameplay.Quests.Cleared.Add(Daily,1).Add(oldDaily,1);
        var state=c.Gameplay.Quests with {DailyDay=20261114,Cleared=flags,
            Active=c.Gameplay.Quests.Active.Add(eventId,LocalQuestsRules.InitialActive(activity))};
        c=c with {Gameplay=c.Gameplay with {Quests=state}};
        var command=new LocalQuestCompleteCommand(Daily);
        var receipt=new LocalQuestCompletionReceipt(Daily,daily.Hash,0,c.Level,13,0,[]);
        var next=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(),
            new LocalRewardReceipt("quest:"+Daily,JsonSerializer.Serialize(command),JsonSerializer.Serialize(receipt)),c);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,c,next,default))
        {
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await f.Reconnect(Guid.NewGuid());
        var now=new DateTimeOffset(2026,11,16,6,0,0,TimeSpan.FromHours(8));
        var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            _=>null,new FoundationExecutor(),clock:()=>now);
        async Task Run(SessionCommand request,LocalGameplayStatus expected,bool changed)
        {
            var effect=await executor.ExecuteAsync(request,f.Context(),default);
            using var write=effect.Prepared;
            var outcome=(LocalGameplayOutcome)(write?.Success??effect).Outcome!;
            Check.Equal(expected,outcome.Result);
            Check.Equal(changed,write is not null);
            Check.True(write?.Commit() is null);
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        }
        await Run(new LocalDailyQuestRefreshCommand(),LocalGameplayStatus.Initialized,true);
        state=f.Account.Selected!.Gameplay.Quests;
        Check.Equal(20261116L,state.DailyDay);
        Check.True(state.Cleared.ContainsKey(Daily)&&!state.Cleared.ContainsKey(oldDaily));
        Check.True(state.Active.ContainsKey(eventId));
        Check.True(LocalQuestsModule.ProjectionPackets(f.Account.Selected,f.Assets,catalog).Any(p=>p.Opcode==561));
        await Run(command,LocalGameplayStatus.Completed,false);
        await Run(new LocalQuestAcceptCommand(Daily),LocalGameplayStatus.Rejected,false);
        await Run(new LocalQuestAcceptCommand(eventId),LocalGameplayStatus.Rejected,false);
        await Run(new LocalQuestTriggerCommand(eventId,0,0),LocalGameplayStatus.Rejected,false);
        await Run(new LocalQuestCompleteCommand(eventId),LocalGameplayStatus.Rejected,false);
        await Run(new LocalQuestAbandonCommand(eventId),LocalGameplayStatus.Abandoned,true);
        await Run(new LocalQuestAcceptCommand(eventId),LocalGameplayStatus.Rejected,false);
        now=now.AddDays(1);
        await Run(command,LocalGameplayStatus.Rejected,false);
        await Run(new LocalQuestAcceptCommand(Daily),LocalGameplayStatus.Accepted,true);
        await Run(new LocalQuestTriggerCommand(Daily,0,0),LocalGameplayStatus.Progressed,true);
        await Run(command,LocalGameplayStatus.Completed,true);
        Check.True(f.Assets.Receipts.ContainsKey("quest:"+Daily)&&f.Assets.Receipts.ContainsKey($"quest-daily:{Daily}:20261117"));
    }

    private static LocalQuestDefinition DuskyProof()=>LocalQuestCatalog.Parse(22544,"""
            [grade]
            `[proof]`
            [level]
            110 10000
            [attribute]
            `reset monthly`
            [/attribute]
            [type]
            `[legion operation clear]`
            [int data]
            103 17 1
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            10352021 1 10343400 45
            [/reward int data]
            [pre required quest]
            21284
            [/pre required quest]
            """,retainUnsupportedEligibility:true,isClient110:true);

    private static async Task DuskyWeekly()
    {
        const ushort id=22544,prerequisite=21284;
        var quest=DuskyProof();
        Check.True(!LocalDailyQuestRules.Supported(quest));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest,
            LocalQuestCatalog.Parse(prerequisite,LocalGameplayRulesTests.MeetNpc),quest with {Id=22545}){Award=0};
        await using var f=await QuestCinematicTests.Fixture.Create("dusky-weekly",catalog:catalog);
        var now=new DateTimeOffset(2026,12,31,5,59,59,TimeSpan.FromHours(8));
        var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(110),
            item=>item is 10352021 or 10343400?Item(item):null,new FoundationExecutor(),clock:()=>now);
        var refresh=new LocalDailyQuestRefreshCommand();
        var accept=new LocalQuestAcceptCommand(id);
        var claim=new LocalQuestCompleteCommand(id);
        LocalQuestState State()=>f.Account.Selected!.Gameplay.Quests;
        async Task Run(SessionCommand command,LocalGameplayStatus expected,bool writes)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            var outcome=(LocalGameplayOutcome)(prepared?.Success??effect).Outcome!;
            Check.True(expected==outcome.Result,$"{command}: expected {expected}, got {outcome.Result}: {outcome.Reason}");
            Check.Equal(writes,prepared is not null);
            Check.True(prepared?.Commit() is null);
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        }
        async Task ClearLargo(string evidence)
        {
            var clear=new LocalQuestDungeonEvent(evidence,100003433,LocalQuestDungeonEventKind.DungeonCleared){DuskyOperation=17};
            await f.Save(LocalQuestsRules.AdvanceDungeon(f.Account.Selected!,f.Assets,clear,catalog));
        }

        var c=f.Account.Selected!;
        await f.Save(c with {Level=110});
        await Run(accept,LocalGameplayStatus.Rejected,false);
        c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {Quests=State() with
            {Cleared=State().Cleared.Add(prerequisite,1).Add(id,1).Add(22545,1)}}});
        await Run(refresh,LocalGameplayStatus.Initialized,true);
        Check.True(State().Cleared.ContainsKey(id)&&State().DailyDay==0);
        await Run(accept,LocalGameplayStatus.Rejected,false);
        now=now.AddSeconds(1);
        Check.True(LocalDailyQuestRules.DuskyRefreshDue(State(),catalog,now));
        await Run(refresh,LocalGameplayStatus.Initialized,true);
        Check.True(!State().Cleared.ContainsKey(id)&&State().Cleared.ContainsKey(prerequisite)&&State().Cleared.ContainsKey(22545));
        await Run(accept,LocalGameplayStatus.Accepted,true);
        await Run(claim,LocalGameplayStatus.Rejected,false);
        await ClearLargo("dusky-first");
        await Run(claim,LocalGameplayStatus.Completed,true);
        string first=LocalDailyQuestRules.CompletionKey(f.Account.Selected!.Gameplay,quest);
        Check.True(f.Assets.Receipts.ContainsKey(first)&&first!="quest:22544");
        await f.Reconnect(Guid.NewGuid());
        now=now.AddDays(1); // A Friday, but a new calendar year and month.
        Check.True(!LocalDailyQuestRules.DuskyRefreshDue(State(),catalog,now));
        await Run(refresh,LocalGameplayStatus.Unchanged,false);
        await Run(accept,LocalGameplayStatus.Rejected,false);
        await Run(claim,LocalGameplayStatus.Completed,false);
        now=now.AddDays(6);
        await Run(accept,LocalGameplayStatus.Accepted,true);
        await Run(claim,LocalGameplayStatus.Rejected,false);
        await ClearLargo("dusky-second");
        now=now.AddDays(7); // Completed but unclaimed proof carries over.
        await Run(claim,LocalGameplayStatus.Completed,true);
        string second=LocalDailyQuestRules.CompletionKey(f.Account.Selected!.Gameplay,quest);
        Check.True(second!=first&&f.Assets.Receipts.ContainsKey(first)&&f.Assets.Receipts.ContainsKey(second));
        Check.Equal(Client110WeeklyLimits.Week(now),State().DuskyProofWeek);
        now=now.AddDays(-7);
        await Run(accept,LocalGameplayStatus.Rejected,false);
        await Run(claim,LocalGameplayStatus.Completed,false);
        Check.Equal(2u,f.Assets.Items.Single(i=>i.Template.TemplateId==10352021).Count);
        Check.Equal(90u,f.Assets.Items.Single(i=>i.Template.TemplateId==10343400).Count);
    }

    private static async Task DuskyOnline()
    {
        var quest=DuskyProof();
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var bootstrap=new OnlineBootstrap();
        await using var session=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.Create("dusky-ping",session.Id,catalog);
        var now=DateTimeOffset.UtcNow;
        var c=f.Account.Selected!;
        await f.Save(c with {Level=110,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {DuskyProofWeek=Client110WeeklyLimits.Week(now.AddDays(-7)),Cleared=c.Gameplay.Quests.Cleared.Add(21284,1).Add(quest.Id,1)}}});
        bootstrap.State=new OnlineState(f.Account,f.Assets);
        var progression=new LocalGameplayRulesTests.ProgressionCatalog(110);
        bootstrap.Inner=new LocalQuestsExecutor(f.AssetsStore,catalog,progression,_=>null,
            new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates(),progression:progression),clock:()=>now);
        await session.SubmitAsync(new ObserveFrameCommand("SyntheticDailyBootstrap"));
        using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
        var handler=Client110QuestsCommerceModule.Routes(entry.Routes(),catalog).Single(x=>x.Key.Opcode==LocalEntryPackets.PingOpcode).Value;
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        var body=new byte[17];
        var ping=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,LocalEntryPackets.PingOpcode,10,false,body,body);
        await handler.HandleAsync(ping,context,default);
        var durable=(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!;
        Check.True(!durable.Gameplay.Quests.Cleared.ContainsKey(quest.Id));
        Check.Equal(Client110WeeklyLimits.Week(now),durable.Gameplay.Quests.DuskyProofWeek);
        Check.Bytes(Client110QuestPackets.AvailableQuests(110,[quest.Id]),sent.Single(p=>p.Opcode==Client110QuestPackets.AvailableQuestsOpcode).Body);
        var expected=Client110QuestsCommerceModule.BuildClearedQuestIds(durable,quests:catalog);
        Check.True(!expected.Contains((uint)quest.Id));
        Check.Bytes(Client110QuestPackets.ClearedQuests(expected),sent.Single(p=>p.Opcode==Client110QuestPackets.ClearedQuestsOpcode).Body);
        sent.Clear();
        await handler.HandleAsync(ping,context,default);
        Check.Equal(LocalEntryPackets.PingOpcode,sent.Single().Opcode);
    }

    private static async Task OnlineProjection()
    {
        string text=LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[daily mission]",StringComparison.Ordinal);
        var quest=LocalQuestCatalog.Parse(Daily,text);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(quest);
        var bootstrap=new OnlineBootstrap();
        await using var session=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.Create("daily-ping",session.Id,catalog);
        var now=DateTimeOffset.UtcNow;
        var c=f.Account.Selected!;
        long previous=LocalProgressionRules.DayKey(now.AddDays(-1));
        await f.Save(c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {DailyDay=previous,DailyCycleExpandedSince=previous,Cleared=c.Gameplay.Quests.Cleared.Add(Daily,1)}}});
        bootstrap.State=new OnlineState(f.Account,f.Assets);
        bootstrap.Inner=new LocalQuestsExecutor(f.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            _=>null,new LocalEntryExecutor(f.EntryStore,new LocalEntryTests.SyntheticTemplates()),clock:()=>now);
        await session.SubmitAsync(new ObserveFrameCommand("SyntheticDailyBootstrap"));
        using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
        var module=new LocalQuestsModule(catalog,LocalAssetsModule.ProjectGameplayAsync);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(module.Routes(entry.Routes())),new MemorySink(),NullLogger.Instance,()=>session);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,1715,new byte[17],10);
        Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1715,10)).Body);
        await LocalEntryTests.ReadExpected(socket,0,561,10);
        Check.Bytes(LocalQuestsPackets.Available(c.Level,[Daily]),(await LocalEntryTests.ReadExpected(socket,0,21,10)).Body);
        var cleared=await LocalEntryTests.ReadExpected(socket,0,356,0);
        Check.True(cleared.Compressed);
        var expected=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expected,30000);expected[4+3156]=1;
        Check.Bytes(expected,Compression.Expand(cleared.Body));
        var durable=(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!;
        Check.Equal(LocalProgressionRules.DayKey(now),durable.Gameplay.Quests.DailyDay);
        Check.True(!durable.Gameplay.Quests.Cleared.ContainsKey(Daily));
        await LocalEntryTests.Send(socket,1715,new byte[17],11);
        await LocalEntryTests.ReadExpected(socket,1,1715,11);
        await LocalEntryTests.Send(socket,1715,new byte[17],12);
        await LocalEntryTests.ReadExpected(socket,1,1715,12);
        await server.StopAsync();
    }

    private sealed record OnlineState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }

    private sealed class OnlineBootstrap : ICommandExecutor
    {
        public OnlineState State {get;set;}=null!;
        public ICommandExecutor Inner {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticDailyBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticDailyBootstrap",State))
                :Inner.ExecuteAsync(command,context,token);
    }

    private static async Task Actual()
    {
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare();
        ushort[] daily=[2683,2901,2902,2942,4099,4100,4111,4112,6115,6117,8557,8714,8746,8926,10019,
            13031,13033,13036,13037,13040,13041,13044,13047,13050,13053,13056];
        var templates=new LocalPvfItemTemplates(resources);
        var commerce=new LocalCommerceCatalog(resources);
        commerce.PrepareGiftBoxes(daily.SelectMany(id=>catalog.Get(id)!.Rewards).Select(row=>row.Template),templates);
        templates.Prepare(daily.SelectMany(id=>catalog.Get(id)!.Rewards.Concat(catalog.Get(id)!.Materials)).Select(row=>row.Template));
        Check.True(catalog.All.Where(LocalDailyQuestRules.Supported).Select(quest=>quest.Id).SequenceEqual(daily));
        foreach(ushort id in daily)
        {
            var quest=catalog.Get(id)!;
            Check.True(LocalDailyQuestRules.Supported(quest),$"PVF quest {id} did not use the character day");
            foreach(var row in quest.Rewards.Concat(quest.Materials))
                Check.True(templates.Get(row.Template) is not null,$"PVF quest {id} template {row.Template} was not prepared");
        }
        foreach(ushort id in new ushort[]{8317,8539,20583,20629})
            Check.True(catalog.Get(id) is {HasUnsupportedEligibility:true},$"Activity quest {id} did not keep the event qualification");
        catalog.Prepare([Daily,Permanent]);
        await Cycle(false,catalog,templates);
    }
}
