using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic resources and memory persistence. The actual GameSession,
// activation helper and C15/C16/C37 executors run unchanged from the pinned DLL.
internal sealed class RaidRunWitnessFixture : IAsyncDisposable
{
    internal sealed record Seed : SessionCommand;
    internal sealed record Activate : SessionCommand;
    internal sealed record Inspect(LocalDungeonPhase? Phase=null,Action<CommandContext>? Check=null) : SessionCommand;
    internal sealed record Edit(Func<SessionSnapshot,ImmutableArray<IModuleState>> Change) : SessionCommand;
    internal sealed record Outcome(string Status,ImmutableArray<IModuleState> StateChanges,LocalRaidOwnerWitness? Owner=null,LocalRaidRunWitness? Run=null) : IModuleOutcome;
    internal sealed class Clock : TimeProvider
    {public override long TimestampFrequency=>1;public override long GetTimestamp()=>1000;public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.Zero).AddSeconds(1000);}
    internal sealed class Resources : ILocalRaidStageCatalog,ILocalRaidDungeonCatalog,ILocalRaidLobbyCatalog,ILocalDungeonCatalog
    {
        internal StageProgram Program {get;}
        internal LocalRaidDungeonDefinition Prepared {get;}
        internal LocalRaidLobbyDefinition Lobby {get;}=new(7,76,100,12422,new(98,1,800,200,5),new(98,2,900,260,5),767,768,1,12,true,false,new('D',64)){NormalEntryCosts=[new(501,1)],MaximumParties=3};
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Lobby];
        internal Resources(int staticActors=1)
        {
            var at=new StageSourceSpan("synthetic/run-witness.etc",1,100,new('A',64));var hp=new StageSymbol(1,"synthetic HP");
            StageDefinition Phase(byte index)=>new(index,"SYNTHETIC RUN CAPTURE",new("synthetic.img",0),null,[new(new(101+index),null,new(hp,9999),StageDungeonState.Open,1,null,null,null,null,at)],[],[],[],[],[],[],at);
            Program=new(7,new(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),12345)},ImmutableDictionary<string,StageSymbol>.Empty.Add(hp.Name,hp),new(2,[1800,1200],null,300,3,[0,0,0,0],null,12,3,1,[98,2],300,[]),new(null,[],[],[],[],[]),[Phase(0),Phase(1)],[]);
            var layout=new LocalDungeonDefinition(101,1,0,0,0,new(0,0,7001,Enumerable.Range(0,staticActors).Select(i=>new LocalDungeonMonster(checked((uint)(1+i)),1,3)).ToImmutableArray())){ResourceHash=new('F',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            Prepared=new(7,0,101,new('E',64),layout,null);
        }
        public LocalRaidLobbyDefinition? Get(byte type)=>type==7?Lobby:null;
        public bool TryGetOrdinary(byte type,out StageProgram program){program=Program;return type==7;}
        public bool TryGetOrdinary(byte type,byte phase,uint dungeon,out LocalRaidDungeonDefinition definition){definition=Prepared;return type==7&&phase==0&&dungeon==101;}
        public ImmutableArray<uint> Available(int gate,byte level)=>[101];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==101?Prepared.Layout:null;
    }
    internal sealed class Memory : ILocalEntryStore,ILocalAssetsStore
    {
        internal LocalAccountSnapshot Account=null!;internal LocalAssetsSnapshot Assets=null!;
        internal int Prepares,Commits;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {token.ThrowIfCancellationRequested();if(Account.OwnerGuid!=owner||Account.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(Account);}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {token.ThrowIfCancellationRequested();if(Account.OwnerGuid!=expected.OwnerGuid||Account.Selected?.Revision!=expected.Selected?.Revision)throw new LocalEntryLeaseException();return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter actor,LocalAssetsSnapshot next,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();if(!ReferenceEquals(before,Assets)||expected.Selected?.Revision!=Account.Selected?.Revision)throw new LocalEntryLeaseException();Prepares++;
            var proposed=LocalAssetsRules.ProposedGameplayAccount(expected,before,actor,next);
            long revision=proposed.Selected!.Revision;var materialized=next with {Revision=revision,Receipts=next.Receipts.ToImmutableDictionary(p=>p.Key,p=>before.Receipts.ContainsKey(p.Key)?p.Value:p.Value with {Revision=revision})};
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,proposed,materialized));
        }
        private sealed class Write(Memory owner,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;public void Commit(){owner.Account=account;owner.Assets=assets;owner.Commits++;}public void Dispose() { }}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
    private sealed class Executor(RaidRunWitnessFixture f,ICommandExecutor inner) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed)
            {
                var actor=new LocalCharacter(23,0,"WITNESS",0,100,1,12,new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),98,2,900,260,5,0,new('A',64))
                    {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80},Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)}}};
                var account=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[actor],actor);
                var item=new LocalItemAsset(Guid.NewGuid(),new(501,LocalItemKind.Stackable,65,120,ushort.MaxValue,100000,0,1,1,new('C',64)),3,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
                var assets=new LocalAssetsSnapshot(context.SessionId,1,23,12,[]){Items=[item]};
                var channel=new LocalChannelState(LocalChannelKind.Ozma,true,f.Catalog.Lobby.WaitingPoint){SelectionGeneration=9};
                var raid=new LocalRaidState(context.SessionId,1,23,9,Guid.NewGuid(),1,7,LocalRaidMode.Normal,LocalRaidPhase.Preparing,[65],1,23,[23],f.Catalog.Lobby.SourceHash){GroupNumber=1};
                var party=new LocalRaidSubpartyState(context.SessionId,1,23,9,raid.RaidId,Guid.NewGuid(),1,1,[],uint.MaxValue,5,raid.SourceHash);
                f.Store.Account=account;f.Store.Assets=assets;return new("SyntheticOwnerSeed",new Outcome("Seeded",[account,assets,channel,raid,party,LocalDungeonState.Empty]));
            }
            if(command is Activate)
            {
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var raid=context.Snapshot.Get<LocalRaidState>()!;var scope=new StageExecutionScope(context.SessionId,account.Epoch,raid.RaidId,7,0,1,StageRuntimeKernel.SourceIdentity(f.Catalog.Program));var time=new Clock();var utc=time.GetUtcNow();var evidence=Guid.NewGuid();
                var initialized=LocalRaidInitialization.Prepare(f.Catalog.Program,scope,raid.Members,evidence,1000,utc,1,123);
                var planner=new LocalRaidMechanicsPlanner(f.Catalog.Program,initialized.Before,initialized.Mechanics,evidence,1,utc.ToUnixTimeSeconds());
                var deps=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(f.Catalog.Program,1),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var plan=new StageRuntimeKernel().Plan(f.Catalog.Program,initialized.Before,new(scope,0,1000,evidence,initialized.Activation(planner)),deps);
                return await LocalRaidActivation.PrepareAsync(f.Store,f.Store,context,f.Catalog.Lobby,new(f.Catalog.Program,initialized.Before,plan,deps,utc),token);
            }
            if(command is Inspect inspect)
            {
                inspect.Check?.Invoke(context);var owner=LocalRaidOwnerWitness.Capture(context,f.Catalog.Program,token);owner.Revalidate(context,f.Catalog.Program,token);
                var run=inspect.Phase is {} phase?owner.CaptureRun(context,f.Catalog.Prepared,phase,token):null;
                run?.Revalidate(context,f.Catalog.Program,f.Catalog.Prepared,token);
                return new("Witness",new Outcome("Captured",[],owner,run));
            }
            if(command is Edit edit)return new("SyntheticStateEdit",new Outcome("Edited",edit.Change(context.Snapshot)));
            return await inner.ExecuteAsync(command,context,token);
        }
    }
    internal Resources Catalog {get;}internal Memory Store {get;}=new();internal GameSession Session {get;}
    private RaidRunWitnessFixture(int staticActors=1)
    {
        Catalog=new(staticActors);
        var ordinary=new LocalDungeonExecutor(Store,null!,Catalog,new FoundationExecutor(),Store);
        var raids=new LocalRaidDungeonExecutor(Store,Store,Catalog,Catalog,Catalog,ordinary,new Clock());
        Session=new(32,new Executor(this,raids));
    }
    internal static async Task<RaidRunWitnessFixture> Ready(LocalDungeonPhase? phase=null,int staticActors=1)
    {
        var f=new RaidRunWitnessFixture(staticActors);await f.Session.SubmitAsync(new Seed());var activated=await f.Session.SubmitAsync(new Activate());Check.True(activated.Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Activated});
        if(phase is null)return f;var selected=await f.Session.SubmitAsync(new LocalDungeonSelectCommand(101));Check.True(selected.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorAcknowledged});
        if(phase==LocalDungeonPhase.Selecting)return f;var entered=await f.Session.SubmitAsync(new LocalDungeonEnterCommand(101,true,0));Check.True(entered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
        if(phase==LocalDungeonPhase.Loading)return f;var loaded=await f.Session.SubmitAsync(new LocalDungeonLoadedCommand());Check.True(loaded.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});return f;
    }
    internal async Task<Outcome> Capture(LocalDungeonPhase? phase=null)=> (Outcome)(await Session.SubmitAsync(new Inspect(phase))).Outcome!;
    public ValueTask DisposeAsync()=>Session.DisposeAsync();
}
