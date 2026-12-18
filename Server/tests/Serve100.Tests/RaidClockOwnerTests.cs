using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidClockOwnerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        // Synthetic owner/module/lease snapshots only. No DB, real roster, native
        // clock unit, complete runtime coverage or committed admission is claimed.

        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void True(bool value)=>Check.True(value);
        Task Reject<T>(Func<Task> action) where T:Exception=>Check.ThrowsAsync<T>(action);
        var tests=new List<(string,Func<Task>)>();void Add(string name,Func<Task> body)=>tests.Add((name,body));
        Add("earliest declared timer/deferred due and snapshot fence",async()=>
        {
            await using var f=new Fixture();await f.Ready();var e=f.Execution;
            Eq(102L,LocalRaidClockRules.NextDue(e.Stage));Eq(null,LocalRaidClockRules.Due(f.Session.Snapshot,f.Clock));
            f.Clock.Tick=102;var due=LocalRaidClockRules.Due(f.Session.Snapshot,f.Clock)!;
            Eq(e.Stage.Scope,due.Scope);Eq(e.Stage.Version,due.ExpectedVmVersion);Eq(9L,due.SelectionGeneration);
            var cleared=e.Stage with {Cleared=true};Eq(null,LocalRaidClockRules.NextDue(cleared));
        });
        Add("non-due command has no module publication or write",async()=>
        {
            await using var f=new Fixture();await f.Ready();var before=f.Execution;
            var result=await f.Session.SubmitAsync(f.Command());Eq(LocalRaidClockStatus.Skipped,((LocalRaidClockOutcome)result.Outcome!).Result);
            True(ReferenceEquals(before,f.Execution));Eq(0,f.Store.Writes);Eq(1,f.Store.Reads);
        });
        Add("timer then deferred close publish through actual VM and one owner",async()=>
        {
            await using var f=new Fixture();await f.Ready();var before=f.Execution;f.Clock.Tick=102;
            var first=(LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!;
            Eq(LocalRaidClockStatus.Advanced,first.Result);Eq(before.Stage.Version+1,f.Execution.Stage.Version);
            Eq(StageDungeonState.Hidden,f.Execution.Stage.Dungeons[new(102)]);Eq(0,f.Execution.Stage.Timers.Count);
            Eq(StageDungeonState.Open,f.Execution.Stage.Dungeons[new(101)]);f.Clock.Tick=103;
            var second=(LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!;
            Eq(LocalRaidClockStatus.Advanced,second.Result);Eq(StageDungeonState.Closed,f.Execution.Stage.Dungeons[new(101)]);
            Eq(0,f.Execution.Stage.DeferredStates.Length);Eq(0,f.Store.Writes);Eq(null,LocalRaidClockRules.Due(f.Session.Snapshot,f.Clock));
        });
        Add("clock close invalidates old C15 selector before C16",async()=>
        {
            await using var f=new Fixture();await f.Ready();
            var selected=(LocalDungeonOutcome)(await f.Session.SubmitAsync(new LocalDungeonSelectCommand(101))).Outcome!;
            Eq(LocalDungeonStatus.SelectorAcknowledged,selected.Result);var run=f.Session.Snapshot.Get<LocalDungeonState>();
            f.Clock.Tick=103;Eq(LocalRaidClockStatus.Advanced,((LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!).Result);
            var enter=(LocalDungeonOutcome)(await f.Session.SubmitAsync(new LocalDungeonEnterCommand(101,true,0))).Outcome!;
            Eq(LocalDungeonStatus.Rejected,enter.Result);True(ReferenceEquals(run,f.Session.Snapshot.Get<LocalDungeonState>()));Eq(0,f.Store.Writes);
        });
        Add("stale scope version selection generation produce no publication",async()=>
        {
            await using var f=new Fixture();await f.Ready();f.Clock.Tick=103;var before=f.Execution;var command=f.Command();
            foreach(var stale in new[]{command with {Scope=command.Scope with {PhaseGeneration=2}},command with {ExpectedVmVersion=77},command with {SelectionGeneration=8}})
            {Eq(LocalRaidClockStatus.Skipped,((LocalRaidClockOutcome)(await f.Session.SubmitAsync(stale)).Outcome!).Result);True(ReferenceEquals(before,f.Execution));}
            Eq(0,f.Store.Writes);
        });
        Add("lost or divergent durable lease never publishes",async()=>
        {
            await using var f=new Fixture();await f.Ready();f.Clock.Tick=103;var before=f.Execution;
            f.Store.Lost=true;await Reject<LocalEntryLeaseException>(async()=>await f.Session.SubmitAsync(f.Command()));
            True(ReferenceEquals(before,f.Execution));f.Store.Lost=false;f.Store.WrongRevision=true;
            await Reject<LocalEntryLeaseException>(async()=>await f.Session.SubmitAsync(f.Command()));True(ReferenceEquals(before,f.Execution));Eq(0,f.Store.Writes);
        });
        Add("foreign source clock and registry refuse without partial result",async()=>
        {
            await using var f=new Fixture();await f.Ready();f.Clock.Tick=103;var before=f.Execution;
            f.Catalog.Foreign=true;Eq(LocalRaidClockStatus.Rejected,((LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!).Result);
            True(ReferenceEquals(before,f.Execution));f.Catalog.Foreign=false;f.Clock.Frequency=2;
            Eq(LocalRaidClockStatus.Rejected,((LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!).Result);True(ReferenceEquals(before,f.Execution));
            f.Clock.Frequency=1;
            foreach(string? identity in new string?[]{null,new('F',64)})
            {
                await f.Session.SubmitAsync(new PatchExecution(before with {Stage=before.Stage with {RuntimeBindingsIdentity=identity}}));
                var invalid=f.Execution;Eq(LocalRaidClockStatus.Rejected,((LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!).Result);
                True(ReferenceEquals(invalid,f.Execution));
            }
            Eq(0,f.Store.Writes);
        });
        Add("classified VM storage timer is consumed after actual materialization",async()=>
        {
            await using var f=new Fixture("storage");await f.Ready();f.Clock.Tick=102;
            var result=(LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!;
            Eq(LocalRaidClockStatus.Advanced,result.Result);Eq(1,f.Execution.Stage.Symbols[105]);
            Eq(1,result.Plan!.OrderedRequests.OfType<StageStorageOnlySymbolRequest>().Count());Eq(0,f.Store.Writes);
        });
        Add("already materialized pure sanity domain advances with VM timer",async()=>
        {
            await using var f=new Fixture("sanity");await f.Ready();f.Clock.Tick=102;var before=f.Execution;
            Eq(100,before.Mechanics.Sanity!.Members[23].Max);
            var result=(LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!;
            Eq(LocalRaidClockStatus.Advanced,result.Result);Eq(130,f.Execution.Mechanics.Sanity!.Members[23].Max);
            Eq(100,f.Execution.Mechanics.Sanity.Members[23].Current);Eq(0,f.Store.Writes);
        });
        Add("phase clear and unknown external intent cannot be silently consumed",async()=>
        {
            await using var f=new Fixture("clear");await f.Ready();f.Clock.Tick=102;var before=f.Execution;
                var result=(LocalRaidClockOutcome)(await f.Session.SubmitAsync(f.Command())).Outcome!;
            Eq(LocalRaidClockStatus.Rejected,result.Result);True(ReferenceEquals(before,f.Execution));Eq(0,f.Store.Writes);
            var external=new StageExecutionPlan(before.Stage.Scope,before.Stage.Version,Guid.NewGuid(),before.Stage.RuntimeBindingsIdentity!,
                before.Stage, [new SyntheticExternalRequest()],[],1,false);
            Eq(false,LocalRaidClockRules.CanPublish(external));
        });
        Add("cancelled due command preserves prior module",async()=>
        {
            await using var f=new Fixture();await f.Ready();f.Clock.Tick=103;var before=f.Execution;using var stop=new CancellationTokenSource();stop.Cancel();
            await Reject<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Command(),new(f.Session.Id,f.Session.Snapshot),stop.Token));
            True(ReferenceEquals(before,f.Execution));Eq(0,f.Store.Writes);
        });

        foreach(var (name,body) in tests)yield return(name,body);
    }
    sealed class Clock:TimeProvider
    {
        public long Tick=100,Frequency=1;
        public static DateTimeOffset Epoch=>new(2026,11,12,0,0,0,TimeSpan.Zero);
        public override long TimestampFrequency=>Frequency;public override long GetTimestamp()=>Tick;
        public override DateTimeOffset GetUtcNow()=>Epoch.AddSeconds(Tick);
    }
    sealed record Boot:SessionCommand;
    sealed record PatchExecution(LocalRaidExecutionState Execution):SessionCommand;
    sealed record BootOutcome(ImmutableArray<IModuleState> Modules):IModuleOutcome
    {public string Status=>"SyntheticBoot";public ImmutableArray<IModuleState> StateChanges=>Modules;}
    sealed class Fixture:IAsyncDisposable
    {
        public readonly Clock Clock=new();public readonly Catalog Catalog;public readonly Store Store=new();
        public readonly GameSession Session;public readonly LocalRaidClockExecutor Executor;readonly string mode;
        public Fixture(string mode="normal")
        {
            this.mode=mode;Catalog=new(mode);var boot=new Bootstrap(this);
            Executor=new(Store,Catalog,new LocalRaidDungeonExecutor(Store,Store,Catalog,Catalog,Catalog,boot,Clock),Clock);
            Session=new(16,Executor);
        }
        public LocalRaidExecutionState Execution=>Session.Snapshot.Get<LocalRaidExecutionState>()!;
        public LocalRaidClockCommand Command()=>new(Execution.Stage.Scope,Execution.Stage.Version,9);
        public Task<SessionResult> Ready()=>Session.SubmitAsync(new Boot());
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
        sealed class Bootstrap(Fixture f):ICommandExecutor
        {
            public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)
            {
                if(c is PatchExecution patch)return ValueTask.FromResult(new CommandEffect("SyntheticPatch",new BootOutcome([patch.Execution])));
                if(c is not Boot)throw new InvalidOperationException("No synthetic fallback for "+c.GetType().Name);
                var owner=context.SessionId;var p=f.Catalog.Program;var raidId=Guid.Parse("22222222-2222-2222-2222-222222222222");
                var actor=new LocalCharacter(23,0,"CLOCK",0,100,1,13,new(ImmutableDictionary<string,long>.Empty),98,2,100,200,5,0,new('A',64))
                    {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},
                        Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)}}};
                var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
                var channel=new LocalChannelState(LocalChannelKind.Ozma,true,f.Catalog.Lobby.WaitingPoint){SelectionGeneration=9};
                var raid=new LocalRaidState(owner,1,23,9,raidId,1,7,LocalRaidMode.Normal,LocalRaidPhase.Running,[65],1,23,[23],f.Catalog.Lobby.SourceHash){GroupNumber=1};
                var scope=new StageExecutionScope(owner,1,raidId,7,0,1,StageRuntimeKernel.SourceIdentity(p));var evidence=Guid.NewGuid();
                var initial=LocalRaidInitialization.Prepare(p,scope,[23],evidence,100,Clock.Epoch.AddSeconds(100),1,123);
                var planner=new LocalRaidMechanicsPlanner(p,initial.Before,initial.Mechanics,evidence,1,Clock.Epoch.AddSeconds(100).ToUnixTimeSeconds());
                var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(p,1),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var plan=new StageRuntimeKernel().Plan(p,initial.Before,new(scope,0,100,evidence,initial.Activation(planner)),dependencies);
                var mechanics=planner.Materialize(plan,dependencies);
                // Independently exercise the real Entered fact to create these
                // schedules; their due values are not injected into the snapshot.
                var schedulePlanner=new LocalRaidMechanicsPlanner(p,plan.After,mechanics,Guid.NewGuid(),1,Clock.Epoch.AddSeconds(100).ToUnixTimeSeconds());
                dependencies=dependencies with {Domain=schedulePlanner};
                plan=new StageRuntimeKernel().Plan(p,plan.After,new(scope,plan.After.Version,100,schedulePlanner.EvidenceId,
                    new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(102))),dependencies);
                mechanics=schedulePlanner.Materialize(plan,dependencies);
                // Only the fields used by execution.Current are supplied. This is
                // a synthetic historical owner stand-in, never a durable proof.
                var receipt=new LocalRaidAdmissionReceipt("synthetic","synthetic","local",scope,9,23,[23],raid,channel,
                    f.Catalog.Lobby,p.Source,plan.DependenciesIdentity,evidence,"synthetic","synthetic",12,13,0,100,100,1,
                    Clock.Epoch.AddSeconds(100),[],0,null!,1,2,"synthetic");
                var execution=new LocalRaidExecutionState(23,9,plan.After,mechanics,receipt){Origin=new(1,100,Clock.Epoch.AddSeconds(100),123)};
                var party=new LocalRaidSubpartyState(owner,1,23,9,raidId,Guid.NewGuid(),1,1,[65],uint.MaxValue,0,raid.SourceHash);
                f.Store.Account=account;f.Store.Assets=new(owner,1,23,13,[]);
                return ValueTask.FromResult(new CommandEffect("SyntheticBoot",new BootOutcome([account,channel,raid,execution,party])));
            }
        }
    }
    sealed class Catalog(string mode):ILocalRaidStageCatalog,ILocalRaidDungeonCatalog,ILocalRaidLobbyCatalog
    {
        public bool Foreign;public LocalRaidLobbyDefinition Lobby{get;}=new(7,76,100,12422,new(98,1,800,200,5),new(98,2,900,260,5),767,768,1,12,true,false,new('D',64));
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Lobby];public LocalRaidLobbyDefinition? Get(byte type)=>type==7?Lobby:null;
        public StageProgram Program{get;}=Build(mode);
        public bool TryGetOrdinary(byte type,out StageProgram program){program=Foreign?Program with {Source=Program.Source with {RuleEntrySha256=new('9',64)}}:Program;return type==7;}
        public bool TryGetOrdinary(byte type,byte phase,uint id,out LocalRaidDungeonDefinition definition)
        {definition=new(7,0,101,new('E',64),new(101,1,0,0,0,new(0,0,7001,[new(1,1,3)])){ResourceHash=new('F',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null);return type==7&&phase==0&&id==101;}
        static StageProgram Build(string mode)
        {
            var at=new StageSourceSpan("synthetic/clock-owner.etc",1,100,new('A',64));var hp=new StageSymbol(1,"synthetic source HP101");
            var hp2=new StageSymbol(2,"synthetic source HP102");var storage=new StageSymbol(105,"1PHASE SUCCESS");
            var key=new StageTimerKey(StageTimerFamily.Ordinary,1,0);
            StageDungeonDefinition Dungeon(int id)=>new(new(id),null,new(id==101?hp:hp2,9999),StageDungeonState.Open,1,null,null,null,null,at);
            StageAction expire=mode switch {"clear"=>new StageClearPhase(at),
                "sanity"=>new StageOzmaSetSanityMax(30,at),"storage"=>new StageSetSymbol(storage,StageSetOperation.AssignConstant,new StageConstantOperand(1),at),_=>new StageSetDungeonState(new(102),StageDungeonState.Hidden,at)};
            // Expiry is absent from the initial event; schedules follow the real
            // declared Entered event rather than an always-true loop.
            var schedule=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,new(102),at),[],
                [new StageSetTimer(key,2,at),new StageReserveDungeonState(new(101),StageDungeonState.Closed,3,at)],at);
            var onTimer=new StageRule(1,new StageTimerEndedEvent(key,at),[],[expire],at);
            var phase=new StageDefinition(0,"SYNTHETIC CLOCK",new("synthetic.img",0),null,[Dungeon(101),Dungeon(102)],[],[],[schedule,onTimer],[],[],[],at);
            var p=new StageProgram(7,new(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),12345)},
                ImmutableDictionary<string,StageSymbol>.Empty.Add(hp.Name,hp).Add(hp2.Name,hp2).Add(storage.Name,storage),new(2,[1800,1200],null,300,3,[0,0,0,0],null,12,3,1,[98,2],300,[]),new(null,[],[],mode=="sanity"?Sanity(at):[],[],[]),[phase,phase with {WireIndex=1,Rules=[]}],[]);
            return p;
        }
        static ImmutableArray<StageRawRow> Sanity(StageSourceSpan at)
        {
            var values=new (string,int[])[]{("START",[100]),("START MAX",[100]),("LIMIT EXPAND MAX",[130]),("THRONE OF THE CHAOS ENTER LIMIT",[50]),
                ("RETURN VILLAGE",[10]),("REVIVAL COIN",[10]),("EGO IN CHAOS MAP CLEAR",[10]),("SANITY HEAL BUFF",[5,5,300]),("SANITY HEAL BUFF ALWAYS",[5,5]),
                ("EGO IN CHAOS MAP TIME",[60]),("SPECIAL EGO IN CHAOS MAP TIME",[60]),("EGO IN CHAOS MAP RETURN MERCY TIME",[10]),
                ("EGO IN VICTIM MONSTER INDEX",[1]),("EGO OUT VICTIM MONSTER INDEX",[2]),("SPECIAL EGO IN VICTIM MONSTER INDEX",[3]),
                ("SANITY HEAL BUFF GUIDE",[5,5,300]),("SANITY HEAL BUFF ALWAYS GUIDE",[5,5])};
            return ImmutableArray.Create(new StageRawRow("SANITY GAUGE",[],at)).AddRange(values.Select(v=>new StageRawRow(v.Item1,
                v.Item2.Select(n=>(StageRawAtom)new StageRawInteger(n,n.ToString(),2)).ToImmutableArray(),at))).Add(new("/SANITY GAUGE",[],at));
        }
    }
    sealed class Store:ILocalEntryStore,ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;public bool Lost,WrongRevision;public int Reads,Writes;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {token.ThrowIfCancellationRequested();Reads++;if(Lost||Account.OwnerGuid!=owner||Account.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(WrongRevision?Account with {Selected=Account.Selected! with {Revision=99}}:Account);}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Writes++;throw new InvalidOperationException("Synthetic test forbids all asset writes");}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
    }
    sealed record SyntheticExternalRequest:StageRuntimeDomainRequest;

}
