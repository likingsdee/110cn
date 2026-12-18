using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic resources/memory store. Actual copied GameSession, entry,
// revival, Luck and delegated-combat owners plus frozen adapters execute.
// No DB/provider or real combat authentication is claimed.
internal sealed class RaidPreyReturnOwnerFixture : IAsyncDisposable
{
    internal sealed record Seed : SessionCommand;
    internal sealed record Activate : SessionCommand;
    internal sealed record Inspect(LocalDungeonPhase? Phase=null,Action<CommandContext>? Check=null) : SessionCommand;
    internal sealed record Edit(Func<SessionSnapshot,ImmutableArray<IModuleState>> Change) : SessionCommand;
    internal sealed record Outcome(string Status,ImmutableArray<IModuleState> StateChanges,LocalRaidOwnerWitness? Owner=null,LocalRaidRunWitness? Run=null) : IModuleOutcome;
    internal sealed class Clock : TimeProvider
    {internal long Tick=1000;public override long TimestampFrequency=>1;public override long GetTimestamp()=>Tick;public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.Zero).AddSeconds(Tick);}
    internal sealed class Resources : ILocalRaidStageCatalog,ILocalRaidDungeonCatalog,ILocalRaidLobbyCatalog,ILocalDungeonCatalog
    {
        internal StageProgram Program {get;}
        internal LocalRaidDungeonDefinition Prepared {get;}
        internal LocalRaidLobbyDefinition Lobby {get;}=new(3,50,100,12422,new(59,1,800,200,5),new(59,2,900,260,5),767,768,1,12,true,false,new('D',64)){NormalEntryCosts=[new(501,1)],MaximumParties=3};
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Lobby];
        internal Resources(int staticActors=1,bool zeroTail=false,bool externalClock=false,bool zeroCycle=false,bool returnPhase=false,bool returnCycle=false)
        {
            Program=RaidPreyReturnOwnerSources.Program(zeroTail,externalClock,zeroCycle,returnPhase,returnCycle);
            var layout=new LocalDungeonDefinition(4988,1,0,0,0,new(0,0,7001,Enumerable.Range(0,staticActors).Select(i=>new LocalDungeonMonster(checked((uint)(1+i)),1,3)).ToImmutableArray())){ResourceHash=new('F',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            Prepared=new(3,0,4988,new('E',64),layout,null);
        }
        public LocalRaidLobbyDefinition? Get(byte type)=>type==3?Lobby:null;
        public bool TryGetOrdinary(byte type,out StageProgram program){program=Program;return type==3;}
        public bool TryGetOrdinary(byte type,byte phase,uint dungeon,out LocalRaidDungeonDefinition definition){definition=Prepared;return type==3&&phase==0&&dungeon==4988;}
        public ImmutableArray<uint> Available(int gate,byte level)=>[4988];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==4988?Prepared.Layout:null;
    }
    internal sealed class Memory : ILocalEntryStore,ILocalAssetsStore
    {
        internal LocalAccountSnapshot Account=null!;internal LocalAssetsSnapshot Assets=null!;
        internal int Prepares,Commits,Disposals;internal string? CommitFailure;internal Action? OnPrepared;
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
            var write=new Write(this,proposed,materialized);OnPrepared?.Invoke();return ValueTask.FromResult<IPreparedLocalAssetsWrite>(write);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter actor,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? growth,CancellationToken token)
        {if(growth is not null)throw new NotSupportedException();_=proof.Events(expected,before,next);return PrepareGameplayChangeAsync(expected,before,actor,next,token);}
        private sealed class Write(Memory owner,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {private bool disposed;public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
         public void Commit(){if(owner.CommitFailure=="known")throw new LocalEntryPersistenceException("memory commit",new IOException("known rollback"));if(owner.CommitFailure=="unknown")throw new IOException("unknown outcome");owner.Account=account;owner.Assets=assets;owner.Commits++;}
         public void Dispose(){if(!disposed){disposed=true;owner.Disposals++;}}}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }
    private sealed class Executor(RaidPreyReturnOwnerFixture f,ICommandExecutor inner) : ICommandExecutor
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
                var channel=new LocalChannelState(LocalChannelKind.Prey,true,f.Catalog.Lobby.WaitingPoint){SelectionGeneration=9};
                var raid=new LocalRaidState(context.SessionId,1,23,9,Guid.NewGuid(),1,3,LocalRaidMode.Normal,LocalRaidPhase.Preparing,[65],1,23,[23],f.Catalog.Lobby.SourceHash){GroupNumber=1};
                var party=new LocalRaidSubpartyState(context.SessionId,1,23,9,raid.RaidId,Guid.NewGuid(),1,1,[],uint.MaxValue,5,raid.SourceHash);
                f.Store.Account=account;f.Store.Assets=assets;return new("SyntheticOwnerSeed",new Outcome("Seeded",[account,assets,channel,raid,party,LocalDungeonState.Empty]));
            }
            if(command is Activate)
            {
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var raid=context.Snapshot.Get<LocalRaidState>()!;var scope=new StageExecutionScope(context.SessionId,account.Epoch,raid.RaidId,3,0,1,StageRuntimeKernel.SourceIdentity(f.Catalog.Program));var time=f.Time;var utc=time.GetUtcNow();var evidence=Guid.NewGuid();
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
    internal Clock Time {get;}=new();
    internal Resources Catalog {get;}internal Memory Store {get;}=new();internal GameSession Session {get;}
    private RaidPreyReturnOwnerFixture(int staticActors=1,bool zeroTail=false,bool externalClock=false,bool zeroCycle=false,bool returnPhase=false,bool returnCycle=false)
    {
        Catalog=new(staticActors,zeroTail,externalClock,zeroCycle,returnPhase,returnCycle);
        var townEntry=new LocalEntryExecutor(Store,new Templates(),Routes,raids:Catalog);
        var ordinary=new LocalDungeonExecutor(Store,Routes,Catalog,townEntry,Store);
        var combat=new LocalDungeonCombatExecutor(Store,new Quests(),new Progression(),new Experience(),ordinary,true,timeProvider:Time,raidStages:Catalog,raidDungeons:Catalog);
        var raids=new LocalRaidDungeonExecutor(Store,Store,Catalog,Catalog,Catalog,combat,Time);
        var revival=new LocalRevivalExecutor(Store,raids,()=>Time.Tick);
        var returns=new LocalRaidPreyReturnExecutor(Store,Store,Catalog,Catalog,revival,Routes,Time);
        var gm=new LocalGmExecutor(Store,new Quests(),_=>null,new LocalGmPolicy(["local"]),returns);
        var luck=new LocalDungeonLuckExecutor(Store,new LuckPolicy(),gm,Time);
        Session=new(32,new Executor(this,luck));
    }
    internal RoutesResource Routes {get;}=new();
    internal sealed class Templates:ILocalCharacterTemplates{public LocalCharacterTemplate? Get(byte job)=>null;}
    internal sealed class RoutesResource:ILocalTownRoutes
    {public bool IsRoom(ushort town,ushort area)=>false;public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==59&&area is 2 or 3&&level==100&&x<=2000&&y<=1000;public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte level)=>false;public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;}
    // Synthetic policy; the actual existing Luck executor and prepared store
    // perform the write. This is not a recovered balance/rate declaration.
    internal sealed class LuckPolicy:ILocalDungeonLuckPolicy
    {public string Hash=>new('A',64);public int PointsPerFatigue=>0;public int PointsPerPlayInterval=>1;public int PlayIntervalMinutes=>1;public int LookupMultiplier(int points)=>0;public int LookupRareDeduction(int level,int difference)=>0;}
    internal async Task AccrueLuck()
    {
        var account=Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var clock=Session.Snapshot.Get<LocalDungeonLuckClock>();
        if(clock?.Current(account)!=true)
        {
            var started=await Session.SubmitAsync(new LocalDungeonLuckTickCommand(account.Selected!.Id,clock?.Timestamp??0));
            Check.True(started.Outcome is LocalDungeonLuckTickOutcome {Status:"Started"});clock=Session.Snapshot.Get<LocalDungeonLuckClock>()!;
        }
        long revision=Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;int prepares=Store.Prepares,commits=Store.Commits;
        Time.Tick=checked(clock.Timestamp+60);
        var accrued=await Session.SubmitAsync(new LocalDungeonLuckTickCommand(account.Selected!.Id,clock.Timestamp));
        Check.True(accrued.Outcome is LocalDungeonLuckTickOutcome {Status:"Accrued"});
        Check.Equal(revision+1,Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(revision+1,Session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(prepares+1,Store.Prepares);Check.Equal(commits+1,Store.Commits);
    }
    internal async Task AdvanceDurableOnly()
    {
        // A real prepared gameplay write without publishing it to this session
        // models an out-of-date cached command against a newer durable row.
        var account=Store.Account;var before=Store.Assets;var actor=account.Selected!;
        var next=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {LuckPoints=actor.Gameplay.Progression.LuckPoints+1}}};
        using var write=await Store.PrepareGameplayChangeAsync(account,before,next,before,default);
        Check.Equal(account.Selected!.Revision+1,write.ProposedAccount.Selected!.Revision);write.Commit();
    }
    internal sealed class Quests:ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition q,byte l)=>0;}
    internal sealed class Progression:ILocalProgressionCatalog
    {public long ThresholdForNext(byte l)=>long.MaxValue;public ushort SkillPointsAtLevel(byte l)=>0;public LocalCharacterStats Growth(byte j,byte l,byte g,LocalCharacterStats s)=>s;}
    internal sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('1',64);public uint Reward(uint m,uint p,uint t,decimal x)=>0;}
    internal LocalDungeonDeathCommand Death()
    {var run=Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);var body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),23);return new(actor,23,body.ToImmutableArray());}
    internal static async Task<RaidPreyReturnOwnerFixture> Ready(LocalDungeonPhase? phase=null,int staticActors=1,bool zeroTail=false,bool externalClock=false,bool zeroCycle=false,bool returnPhase=false,bool returnCycle=false)
    {
        var f=new RaidPreyReturnOwnerFixture(staticActors,zeroTail,externalClock,zeroCycle,returnPhase,returnCycle);await f.Session.SubmitAsync(new Seed());var activated=await f.Session.SubmitAsync(new Activate());Check.True(activated.Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Activated});
        if(phase is null)return f;var selected=await f.Session.SubmitAsync(new LocalDungeonSelectCommand(4988));Check.True(selected.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorAcknowledged});
        if(phase==LocalDungeonPhase.Selecting)return f;var entered=await f.Session.SubmitAsync(new LocalDungeonEnterCommand(4988,true,0));Check.True(entered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
        if(phase==LocalDungeonPhase.Loading)return f;var loaded=await f.Session.SubmitAsync(new LocalDungeonLoadedCommand());Check.True(loaded.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});return f;
    }
    internal async Task<Outcome> Capture(LocalDungeonPhase? phase=null)=> (Outcome)(await Session.SubmitAsync(new Inspect(phase))).Outcome!;
    public ValueTask DisposeAsync()=>Session.DisposeAsync();
}
