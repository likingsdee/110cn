using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic quests in disposable schemas.
internal static partial class QuestCallbackReplayTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Populated quest projections reuse unchanged manual eligibility and preserve every native list",PopulatedProjection);
        yield return("Battle death projections reuse session quest encodings through progress failure replay and character change",BattleProjection);
        yield return("Quest projection refreshes material counts level gates and same-size answer changes",ProjectionInputs);
        yield return("Past quests native wire and resource eligibility preserve level branches children and excluded awards",PastRules);
    }

    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Past quests MySQL preview rollback cancellation repeat and replacement owner retain zero rewards",PastLifecycle);
        yield return("Past quests real TCP1422 then1449 publishes committed flags active and manual without invented ACK",PastTcp);
        yield return("Quest callback replay keeps twenty active confirmations bounded and revalidates changes failures cancellation and owners",Lifecycle);
        yield return("Real TCP repeated readonly quest33 sends one ACK without projections and retains rejection and fresh owner replies",TcpReplay);
    }

    private static LocalQuestDefinition Range=>LocalQuestCatalog.Parse(3156,LocalGameplayRulesTests.MeetNpc
        .Replace("meet npc","reach the range",StringComparison.Ordinal)
        .Replace("[sub type]\n-1","[sub type]\n1",StringComparison.Ordinal)
        .Replace("100\n[/int data]","38 3 445 115 400 300\n[/int data]",StringComparison.Ordinal));
    private static LocalQuestDefinition Npc=>LocalQuestCatalog.Parse(3150,LocalGameplayRulesTests.MeetNpc);
    private static async Task Lifecycle()
    {
        var definitions=new[]{Range,Npc}.Concat(Enumerable.Range(1000,19).Select(id=>Range with {Id=(ushort)id})).ToArray();
        await using var f=await Fixture.Create("lifecycle",new LocalGameplayRulesTests.QuestCatalog(definitions));
        foreach(var q in definitions.Take(20))
        {
            var accepted=await f.Apply(new LocalQuestAcceptCommand(q.Id));
            Check.Equal(LocalGameplayStatus.Accepted,accepted.Result);Check.Equal(LocalQuestReply.FullProjection,accepted.QuestReply);
        }
        var capacity=await f.Apply(new LocalQuestAcceptCommand(1018));Rejected(capacity);
        Check.Equal(20,f.Account.Selected!.Gameplay.Quests.Active.Count);
        Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(1018));

        var failed=await f.Apply(new LocalQuestTriggerCommand(1000,0,1));Rejected(failed);
        Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(1000));
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>
                await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(1000,0,0),f.Context(),cancel.Token));
        }
        Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(1000));
        string unchanged=await f.FactsAsync();long revision=f.Account.Selected.Revision;
        await f.ExecuteSqlAsync("""
            CREATE TRIGGER callback_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='readonly callback wrote'
            """);
        try
        {
            foreach(var q in definitions.Take(20).Where(q=>q.Id!=3150))
            {
                var first=await f.Apply(new LocalQuestTriggerCommand(q.Id,0,0));
                Check.Equal(LocalGameplayStatus.Progressed,first.Result);Check.Equal(LocalQuestReply.AckOnly,first.QuestReply);
                Check.Equal(0U,first.Remaining);
                for(int repeat=0;repeat<3;repeat++)
                    Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(new LocalQuestTriggerCommand(q.Id,0,0))).QuestReply);
            }
            Check.Equal(19,f.Replay.ConfirmedTriggers.Count);Check.Equal(unchanged,await f.FactsAsync());
            Check.Equal(revision,f.Account.Selected.Revision);
            var writeFailed=await f.Apply(new LocalQuestTriggerCommand(3150,0,0));
            Rejected(writeFailed,LocalGameplayStatus.PersistenceFailure);Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(3150));
            Check.Equal(unchanged,await f.FactsAsync());
        }
        finally{await f.ExecuteSqlAsync("DROP TRIGGER callback_no_write");}

        // Discarding a prepared progress write must not acknowledge its facts.
        var discarded=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3150,0,0),f.Context(),default);
        Check.True(discarded.Prepared is not null);
        using(discarded.Prepared!)
            Check.True(((LocalGameplayOutcome)discarded.Prepared!.Success.Outcome!).QuestReplay!.ConfirmedTriggers.ContainsKey(3150));
        Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(3150));Check.Equal(unchanged,await f.FactsAsync());
        var progressed=await f.Apply(new LocalQuestTriggerCommand(3150,0,0));
        Check.Equal(LocalQuestReply.FullProjection,progressed.QuestReply);Check.Equal(revision+1,f.Account.Selected!.Revision);
        Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(new LocalQuestTriggerCommand(3150,0,0))).QuestReply);
        // Another task changed durable gameplay facts: the old range ACK is stale.
        Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestTriggerCommand(3156,0,0))).QuestReply);
        Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(new LocalQuestTriggerCommand(3156,0,0))).QuestReply);
        foreach(var q in definitions.Take(20).Where(q=>q.Id is not (3150 or 3156)))
            Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestTriggerCommand(q.Id,0,0))).QuestReply);
        Check.Equal(20,f.Replay.ConfirmedTriggers.Count);

        // Already-confirmed callbacks still validate the resource and phase.
        var replay=f.Replay;
        var changedCatalog=new LocalGameplayRulesTests.QuestCatalog(Range with {Hash=new string('F',64)});
        var staleResource=await f.Executor(changedCatalog).ExecuteAsync(new LocalQuestTriggerCommand(3156,0,0),f.Context(),default);
        Rejected((LocalGameplayOutcome)staleResource.Outcome!);Check.True(ReferenceEquals(replay,f.Replay));
        var loading=f.Account with {Phase=LocalEntryPhase.TownLoading};
        var wrongPhase=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3156,0,0),f.Context(loading),default);
        Rejected((LocalGameplayOutcome)wrongPhase.Outcome!);

        var abandoned=await f.Apply(new LocalQuestAbandonCommand(1000));
        Check.Equal(LocalGameplayStatus.Abandoned,abandoned.Result);Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(1000));
        await f.Apply(new LocalQuestAcceptCommand(1018));
        Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestTriggerCommand(1018,0,0))).QuestReply);
        Check.True(f.Replay.ConfirmedTriggers.Count<=20);
        var oldAccount=f.Account;var oldAssets=f.Assets;var oldReplay=f.Replay;
        await f.Reconnect(Guid.NewGuid());
        var old=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3156,0,0),Context(oldAccount,oldAssets,oldReplay),default);
        Rejected((LocalGameplayOutcome)old.Outcome!,LocalGameplayStatus.LeaseLost);
        Check.Equal(LocalQuestReply.AckOnly,(await f.Apply(new LocalQuestTriggerCommand(3156,0,0))).QuestReply);
        Check.Equal(1,f.Replay.ConfirmedTriggers.Count);
        Check.Equal(LocalQuestReply.Suppressed,(await f.Apply(new LocalQuestTriggerCommand(3156,0,0))).QuestReply);
        var completed=await f.Apply(new LocalQuestCompleteCommand(3156));
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);Check.True(!f.Replay.ConfirmedTriggers.ContainsKey(3156));
        Check.Equal(1,f.Assets.Receipts.Count);Check.Equal(250U,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.True(LocalItemRules.All(f.Assets).IsEmpty);
    }

    private static async Task TcpReplay()
    {
        var bootstrap=new Bootstrap();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Fixture.Create("tcp",new LocalGameplayRulesTests.QuestCatalog(Range),owner.Id);
        await f.Apply(new LocalQuestAcceptCommand(3156));
        bootstrap.Fixture=f;await owner.SubmitAsync(new ObserveFrameCommand("SyntheticQuestCallbackBootstrap"));
        string unchanged=await f.FactsAsync();long revision=f.Account.Selected!.Revision;
        await TcpBurst(owner,f,179);
        Check.Equal(unchanged,await f.FactsAsync());Check.Equal(revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(1,owner.Snapshot.Get<LocalQuestAcceptReplay>()!.ConfirmedTriggers.Count);

        // A new actual GameSession/SQLite owner must consume a new ACK.
        var replacementBootstrap=new Bootstrap();await using var replacement=new GameSession(8,replacementBootstrap);
        await f.Reconnect(replacement.Id);replacementBootstrap.Fixture=f;
        await replacement.SubmitAsync(new ObserveFrameCommand("SyntheticQuestCallbackBootstrap"));
        await TcpBurst(replacement,f,3);
        Check.Equal(revision,replacement.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(0U,replacement.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Experience);
        Check.True(replacement.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.IsEmpty);
    }

    private static async Task TcpBurst(GameSession owner,Fixture f,int count)
    {
        using var entry=new LocalEntryModule(f.Store,[],()=>0);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())),
            sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));await server.StartAsync(deadline.Token);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] callback=Convert.FromHexString("2100540C0000");
        for(int index=0;index<count;index++)await LocalEntryTests.Send(client,33,callback,checked((ushort)(100+index)));
        Check.Bytes([1,0x54,0x0C,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,33,100)).Body);
        // A rejected request is a real ordered TCP barrier: any extra ACK or
        // task projection left by the burst fails the next exact frame check.
        await LocalEntryTests.Send(client,33,Convert.FromHexString("2100540C0100"),500);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(client,1,33,500)).Body);
        await Check.Eventually(()=>sink.Traces.Count(t=>t.Outcome=="Sent"&&t.Class==1&&t.Opcode==33)==2);
        Check.Equal(0,sink.Traces.Count(t=>t.Outcome=="Sent"&&t.Opcode is 561 or 21 or 356));
        Check.Equal(count-1,sink.Count("LocalQuestsTriggerReplaySuppressed"));
        await server.StopAsync();
    }

    private static void Rejected(LocalGameplayOutcome outcome,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
    {Check.Equal(status,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);Check.True(outcome.QuestReplay is null);}
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalQuestAcceptReplay replay)
        =>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalQuestAcceptReplay),replay)));

    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease) : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;set;}
        public required ILocalQuestCatalog Catalog {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        public LocalQuestAcceptReplay Replay {get;set;}=LocalQuestAcceptReplay.Empty;
        public LocalQuestsExecutor Executor(ILocalQuestCatalog? catalog=null)=>new(Store,catalog??Catalog,
            new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        public CommandContext Context(LocalAccountSnapshot? account=null)=>QuestCallbackReplayTests.Context(account??Account,Assets,Replay);
        public async Task<LocalGameplayOutcome> Apply(SessionCommand command)
        {
            var effect=await Executor().ExecuteAsync(command,Context(),default);
            using var prepared=effect.Prepared;var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);
            var outcome=(LocalGameplayOutcome)publication.Outcome!;
            if(outcome.Apply){Account=outcome.Account;Assets=outcome.Assets!;Replay=outcome.QuestReplay??Replay;}
            return outcome;
        }
        public async Task Reconnect(Guid owner)
        {
            await Store.ReleaseOwnerAsync(Account.OwnerGuid,default);
            await database.Factory.ClearPoolAsync();
            Store=new(lease);
            using(var login=await Store.PrepareLoginAsync(owner,default)){login.Commit();Account=login.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
            // Keep the old immutable policy as an adversarial input. The owner
            // fence, rather than fixture cleanup, must invalidate it.
        }
        public async Task ExecuteSqlAsync(string text)
        {
            await using var db=await database.Factory.OpenAsync(default);
            using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync();
        }
        public async Task<string> FactsAsync()
        {
            await using var db=await database.Factory.OpenAsync(default);
            using var sql=db.CreateCommand();sql.CommandText="""
                SELECT c.revision,c.level,c.stats_json,c.gameplay_json,c.gold,c.coin,r.receipts_json
                FROM local_entry_characters c JOIN local_character_receipts r ON r.character_id=c.id
                WHERE c.id=@id
                """;
            sql.Parameters.AddWithValue("@id",Account.Selected!.Id);
            await using var rows=await sql.ExecuteReaderAsync();Check.True(await rows.ReadAsync());
            var facts=new object[rows.FieldCount];rows.GetValues(facts);return JsonSerializer.Serialize(facts);
        }
        public async ValueTask DisposeAsync()
        {
            try{await lease.DisposeAsync();}
            finally{await database.DisposeAsync();}
        }
        public static async Task<Fixture> Create(string name,ILocalQuestCatalog catalog,Guid? owner=null)
        {
            var database=await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                var store=new MySqlStateStore(lease);
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
                using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                    {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
                using(var create=await store.PrepareCreateAsync(account,"Callback"+name,template,1,default)){create.Commit();account=create.Proposed;}
                using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
                {select.Commit();account=select.Proposed;}
                var character=account.Selected! with {Town=38,Area=3,X=596,Y=250,Revision=checked(account.Selected!.Revision+1)};
                using(var position=await store.PrepareSaveAsync(account,account with {Selected=character,Characters=[character]},false,default))
                {position.Commit();account=position.Proposed;}
                return new(database,lease){Store=store,Catalog=catalog,Account=account,Assets=await store.ReadAssetsAsync(account,default)};
            }
            catch
            {
                try{if(lease is not null)await lease.DisposeAsync();}
                finally{await database.DisposeAsync();}
                throw;
            }
        }
    }
    private sealed record BootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public Fixture Fixture {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticQuestCallbackBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticQuestCallbackBootstrap",new BootstrapOutcome(Fixture)))
                :Fixture.Executor().ExecuteAsync(command,context,token);
    }
}
