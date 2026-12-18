using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Independent synthetic ordinary sources. Reuses only the existing memory
// persistence and empty catalogs; actual activation/entry/load/combat are real.
internal sealed class RaidSirocoOccupancyFixture : IAsyncDisposable
{
    internal sealed record Seed : SessionCommand;
    internal sealed record Activate : SessionCommand;
    internal sealed record CachedActivate(LocalRaidActivationBlueprint Blueprint) : SessionCommand;
    internal sealed record Edit(Func<SessionSnapshot,ImmutableArray<IModuleState>> Change) : SessionCommand;
    internal sealed record Inspect(Action<CommandContext> Check) : SessionCommand;
    private sealed record Outcome(string Status,ImmutableArray<IModuleState> StateChanges) : IModuleOutcome;
    internal sealed class Resources : ILocalRaidStageCatalog,ILocalRaidDungeonCatalog,ILocalRaidLobbyCatalog,ILocalDungeonCatalog
    {
        internal byte Type {get;}
        private readonly bool zeroHp;
        private uint FirstDungeon=>Type==6?100000231U:100000592U;
        internal uint Dungeon=>FirstDungeon+(zeroHp?4U:0U);
        internal StageProgram Program {get;}
        internal LocalRaidDungeonDefinition Prepared {get;}
        internal LocalRaidLobbyDefinition Lobby {get;}
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[Lobby];
        internal Resources(byte type,bool zeroTail=false,bool externalClock=false,bool alias=false,bool zeroHp=false,bool closedSelector=false)
        {
            Type=type;this.zeroHp=zeroHp;
            var at=RaidPreyBattleClearSources.Span();
            int[] keys=type==6?[50,51,52,53,55,56,57,54,58,59,60,61,62,63,64,65]:[54,55,56,57,51,58,59,60,61,52,62,53,63,64,65,66];
            var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
            var dungeons=Enumerable.Range(0,16).Select(n=>
            {
                int id=checked((int)FirstDungeon+n);var hp=new StageSymbol(keys[n],$"{id} DGN HP");symbols.Add(hp.Name,hp);
                return new StageDungeonDefinition(new(id),null,new(hp,1),StageDungeonState.Open,1,null,null,null,null,at);
            }).ToImmutableArray();
            var target=dungeons[zeroHp?4:0];
            if(alias)dungeons=dungeons.SetItem(1,dungeons[1] with {HpBinding=target.HpBinding});
            StageRule Rule(int n,StageEvent filter,ImmutableArray<StagePredicate> predicates,params StageAction[] actions)=>new(n,filter,predicates,actions.ToImmutableArray(),at);
            var rules=ImmutableArray.Create(
                Rule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,target.Id,at),[],new StageSetTimer(new(StageTimerFamily.Ordinary,500,777),1,at)),
                Rule(1,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,777),at),[],new StageSetDungeonState(dungeons[1].Id,StageDungeonState.Closed,at)),
                Rule(2,new StageSymbolChangedEvent(target.HpBinding!.Symbol,at),[new StageSymbolComparison(target.HpBinding.Symbol,StageComparison.Equal,0,at)],new StageSetTimer(new(StageTimerFamily.Ordinary,500,888),99,at)),
                Rule(3,new StageDungeonEvent(StageDungeonEventKind.StateChanged,target.Id,at),[new StageDungeonStateEquals(target.Id,StageDungeonState.Cleared,at)],new StageSetTimer(new(StageTimerFamily.Ordinary,500,889),99,at)),
                Rule(4,new StageDungeonEvent(StageDungeonEventKind.Cleared,target.Id,at),[],new StageSetDungeonState(target.Id,StageDungeonState.Closed,at)),
                Rule(5,new StageDungeonEvent(StageDungeonEventKind.GaveUp,target.Id,at),[],new StageSetTimer(new(StageTimerFamily.Ordinary,500,990),99,at),new StageReserveDungeonState(dungeons[3].Id,StageDungeonState.Hidden,0,at)));
            if(zeroHp)rules=rules.SetItem(0,rules[0] with {OrderedActions=rules[0].OrderedActions.Add(new StageSetSymbol(target.HpBinding.Symbol,StageSetOperation.AssignConstant,new StageConstantOperand(0),at))});
            if(zeroTail)rules=rules.SetItem(4,rules[4] with {OrderedActions=rules[4].OrderedActions.Add(new StageReserveDungeonState(dungeons[2].Id,StageDungeonState.Hidden,0,at))});
            if(externalClock)rules=rules.SetItem(1,rules[1] with {OrderedActions=rules[1].OrderedActions.Add(new StageClearPhase(at))});
            var p=RaidPreyBattleClearSources.Fixture(type);
            var second=p.Stages[1].Dungeons[0].HpBinding!.Symbol;symbols.Add(second.Name,second);
            Program=p with {Symbols=symbols.ToImmutable(),Common=p.Common with {RaidMemberMax=type==6?16:12},Stages=[p.Stages[0] with {Dungeons=dungeons,Rules=rules,PurePredicateRuleOrdinals=[]},p.Stages[1]]};
            var phase=Program.Stages[0];
            var typed=phase.Dungeons.Select((d,n)=>d with {TypeRaw=n<4?"gate of rule":"other declared type"}).ToImmutableArray();
            var counts=typed.Take(4).Select((d,n)=>new StageRule(phase.Rules.Length+n,new StageDungeonEvent(StageDungeonEventKind.GaveUp,d.Id,at),
                [new StageDungeonTypeInCountEquals("gate of rule",0,at)],[new StageResetTimer(new(StageTimerFamily.Ordinary,500,777),at)],at));
            Program=Program with {Stages=Program.Stages.SetItem(0,phase with {Dungeons=typed,Rules=phase.Rules.AddRange(counts)})};
            if(closedSelector)
            {
                var ph=Program.Stages[0];int n=ph.Rules.Length;
                var clockRules=ImmutableArray.Create(new StageRule(n,null,[],[new StageSetTimer(new(StageTimerFamily.Ordinary,500,111),1,at)],at),
                    new StageRule(n+1,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,111),at),[],[new StageSetDungeonState(typed[0].Id,StageDungeonState.Closed,at),new StageSetTimer(new(StageTimerFamily.Ordinary,500,112),1,at)],at),
                    new StageRule(n+2,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,112),at),[],[new StageSetTimer(new(StageTimerFamily.Ordinary,500,113),1,at)],at));
                Program=Program with {Stages=Program.Stages.SetItem(0,ph with {Rules=ph.Rules.AddRange(clockRules),PurePredicateRuleOrdinals=[n]})};
            }
            var layout=new LocalDungeonDefinition(Dungeon,1,0,0,0,new(0,0,7001,[new LocalDungeonMonster(1,1,3)]))
                {ResourceHash=new('F',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            Prepared=new(type,0,Dungeon,new('E',64),layout,null);
            ushort town=(ushort)(type==6?83:98);
            Lobby=new(type,(byte)(type==6?67:76),100,12422,new(town,1,800,200,5),new(town,2,900,260,5),767,768,1,(byte)(type==6?16:12),true,false,new('D',64)){NormalEntryCosts=[new(501,1)],MaximumParties=(byte)(type==6?4:3)};
        }
        public LocalRaidLobbyDefinition? Get(byte type)=>type==Type?Lobby:null;
        public bool TryGetOrdinary(byte type,out StageProgram program){program=Program;return type==Type;}
        public bool TryGetOrdinary(byte type,byte phase,uint dungeon,out LocalRaidDungeonDefinition definition){definition=Prepared;return type==Type&&phase==0&&dungeon==Dungeon;}
        public ImmutableArray<uint> Available(int gate,byte level)=>[Dungeon];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==Dungeon?Prepared.Layout:null;
    }
    private sealed class Executor(RaidSirocoOccupancyFixture f,ICommandExecutor inner) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed)
            {
                var actor=new LocalCharacter(23,0,"STAGECLEAR",0,100,1,12,new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),98,2,900,260,5,0,new('A',64))
                    {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80},Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)}}};
                var account=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.TownReady,[actor],actor);
                var item=new LocalItemAsset(Guid.NewGuid(),new(501,LocalItemKind.Stackable,65,120,ushort.MaxValue,100000,0,1,1,new('C',64)),3,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
                var assets=new LocalAssetsSnapshot(context.SessionId,1,23,12,[]){Items=[item]};
                var channel=new LocalChannelState(f.Catalog.Type==6?LocalChannelKind.Siroco:LocalChannelKind.Ozma,true,f.Catalog.Lobby.WaitingPoint){SelectionGeneration=9};
                var raid=new LocalRaidState(context.SessionId,1,23,9,Guid.NewGuid(),1,f.Catalog.Type,LocalRaidMode.Normal,LocalRaidPhase.Preparing,[65],1,23,[23],f.Catalog.Lobby.SourceHash){GroupNumber=1};
                var party=new LocalRaidSubpartyState(context.SessionId,1,23,9,raid.RaidId,Guid.NewGuid(),1,1,[],uint.MaxValue,5,raid.SourceHash);
                f.Store.Account=account;f.Store.Assets=assets;return new("SyntheticStageOwner",new Outcome("Seeded",[account,assets,channel,raid,party,LocalDungeonState.Empty]));
            }
            if(command is CachedActivate cached)return await LocalRaidActivation.PrepareAsync(f.Store,f.Store,context,f.Catalog.Lobby,cached.Blueprint,token);
            if(command is Activate)
            {
                var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var raid=context.Snapshot.Get<LocalRaidState>()!;
                var scope=new StageExecutionScope(context.SessionId,account.Epoch,raid.RaidId,f.Catalog.Type,0,1,StageRuntimeKernel.SourceIdentity(f.Catalog.Program));
                var utc=f.Time.GetUtcNow();var evidence=Guid.NewGuid();
                var initialized=LocalRaidInitialization.Prepare(f.Catalog.Program,scope,raid.Members,evidence,1000,utc,1,123);
                var capsule=LocalRaidSirocoOccupancy.CaptureInitial(context,f.Catalog.Program,initialized.Before,token);
                var planner=new LocalRaidMechanicsPlanner(f.Catalog.Program,initialized.Before,initialized.Mechanics,evidence,1,utc.ToUnixTimeSeconds(),null,capsule);
                var deps=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(f.Catalog.Program,1),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var plan=new StageRuntimeKernel().Plan(f.Catalog.Program,initialized.Before,new(scope,0,1000,evidence,initialized.Activation(planner)),deps);
                var blueprint=new LocalRaidActivationBlueprint(f.Catalog.Program,initialized.Before,plan,deps,utc);
                f.LastActivation=blueprint;
                return await LocalRaidActivation.PrepareAsync(f.Store,f.Store,context,f.Catalog.Lobby,blueprint,token);
            }
            if(command is Edit edit)return new("SyntheticStateEdit",new Outcome("Edited",edit.Change(context.Snapshot)));
            if(command is Inspect inspect){inspect.Check(context);return new("Inspect",new Outcome("Inspected",[]));}
            return await inner.ExecuteAsync(command,context,token);
        }
    }
    internal RaidPreyBattleClearFixture.Clock Time {get;}=new();
    internal RaidPreyBattleClearFixture.Memory Store {get;}=new();
    internal Resources Catalog {get;}
    internal GameSession Session {get;}
    internal LocalRaidActivationBlueprint? LastActivation {get;private set;}
    private RaidSirocoOccupancyFixture(byte type,bool zeroTail,bool externalClock,bool alias,bool zeroHp,bool closedSelector=false)
    {
        Catalog=new(type,zeroTail,externalClock,alias,zeroHp,closedSelector);
        var ordinary=new LocalDungeonExecutor(Store,null!,Catalog,new LocalRaidExecutor(Store,Catalog,new FoundationExecutor(),Store),Store);
        var combat=new LocalDungeonCombatExecutor(Store,new RaidPreyBattleClearFixture.Quests(),new RaidPreyBattleClearFixture.Progression(),new RaidPreyBattleClearFixture.Experience(),ordinary,true,timeProvider:Time,raidStages:Catalog,raidDungeons:Catalog);
        var raids=new LocalRaidDungeonExecutor(Store,Store,Catalog,Catalog,Catalog,combat,Time);
        var gm=new LocalGmExecutor(Store,new RaidPreyBattleClearFixture.Quests(),_=>null,new LocalGmPolicy(["local"]),raids);
        var revival=new LocalRevivalExecutor(Store,gm,()=>Time.Tick);
        var returns=new LocalRaidPreyReturnExecutor(Store,Store,Catalog,Catalog,revival,new Towns(),Time);
        var clocks=new LocalRaidClockExecutor(Store,Catalog,returns,Time,null,Catalog);
        Session=new(32,new Executor(this,clocks));
    }
    internal sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 83 or 98&&area is 2 or 3&&x<=2000&&y<=1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    internal LocalDungeonDeathCommand Death()
    {var run=Session.Snapshot.Get<LocalDungeonState>()!;ushort actor=LocalDungeonNavigation.ActorBase(run);var body=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,actor);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),23);return new(actor,23,body.ToImmutableArray());}
    internal static async Task<RaidSirocoOccupancyFixture> Seeded(bool closedSelector=false)
    {var f=new RaidSirocoOccupancyFixture(6,false,false,false,false,closedSelector);await f.Session.SubmitAsync(new Seed());return f;}
    internal static async Task<RaidSirocoOccupancyFixture> Ready(byte type,bool zeroTail=false,bool externalClock=false,bool alias=false,bool zeroHp=false)
    {
        var f=new RaidSirocoOccupancyFixture(type,zeroTail,externalClock,alias,zeroHp);
        await f.Session.SubmitAsync(new Seed());
        var activated=await f.Session.SubmitAsync(new Activate());Check.True(activated.Outcome is LocalRaidActivationOutcome {Result:LocalRaidActivationStatus.Activated},(activated.Outcome as LocalRaidActivationOutcome)?.Reason??"Activation failed");
        Check.True((await f.Session.SubmitAsync(new LocalDungeonSelectCommand(f.Catalog.Dungeon))).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorAcknowledged});
        Check.True((await f.Session.SubmitAsync(new LocalDungeonEnterCommand(f.Catalog.Dungeon,true,0))).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
        Check.True((await f.Session.SubmitAsync(new LocalDungeonLoadedCommand())).Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded});
        return f;
    }
    public ValueTask DisposeAsync()=>Session.DisposeAsync();
}
