using System.Collections.Immutable;
using System.Reflection;
using Serve100.Game;

namespace Serve100.Tests;

// These source-rule vectors are synthetic; actual resource compatibility is tested separately.
internal static class LocalRaidSharedSourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared source boss death facts require the exact newly dead generated template",BossDeath);
        yield return("Shared source equal writes retain actual native reassert without killing or replacing actor",EqualWrite);
        yield return("Shared source KICK CLEAR consumes the real run and emits source lifecycle followup",Kick);
        yield return("Shared source history detaches planner ownership after exact materialization",History);
        yield return("Shared source cleared intermission ignores expired old phase deadline",Intermission);
        yield return("Shared source clock keeps fallen members until the complete party's last revival window expires",DeathExpiry);
        yield return("Shared source closed symbol input refuses generic client reset writes",ClosedSymbol);
        yield return("Shared source KILL ALL produces exact per-member durable death authority",SourceDeath);
        yield return("Shared source support refuses missing death-return source before admission",MissingDeathSource);
        yield return("Shared source cleared sub-dungeon schedules return delay and exits remaining members on due clock",ClearReturn);
        yield return("Shared source retry cooldown records failed exits by member or group without penalizing clears",RetryCooldown);
    }
    private static Task ClearReturn()=>With(async fixture=>
    {
        var context=fixture.Context;
        var cleared=fixture.Run with {Cleared=true,ClearedAtTick=10};
        var runtime=context.Runtime! with {Runs=context.Runtime!.Runs.SetItem(cleared.PartyId,cleared)};
        Check.Equal(15L,fixture.Services.NextDue(runtime)!.Value);
        context=context with {Kind=LocalRaidSharedRuntimeEventKind.Clock,Runtime=runtime,BeforeRun=null,ProposedRun=null,Tick=15,EvidenceId=Guid.NewGuid()};
        var planner=fixture.Services.CreatePlanner(context);var dependencies=fixture.Dependencies(planner);
        var plan=new StageRuntimeKernel().Plan(context.Program,context.Stage,new(context.Stage.Scope,context.Stage.Version,15,context.EvidenceId,new StageClockFact()),dependencies);
        var result=fixture.Services.MaterializeExternal(context,plan,planner.Materialize(plan,dependencies));
        var after=result.Runs[cleared.PartyId];
        Check.Equal(LocalDungeonPhase.Idle,after.Phase);
        Check.True(after.Members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited));
        Check.Equal(2,result.Effects.OfType<LocalRaidSharedReturnEffect>().Count(effect=>effect.Reason=="source-clear-return"));
        await Task.CompletedTask;
    });
    private static Task RetryCooldown()=>With(async fixture=>
    {
        var context=fixture.Context;
        var dungeon=context.Program.Stages[0].Dungeons[0] with {MemberRetryTimeRaw=90,RetryTimeGroupRaw=2};
        var stage0=context.Program.Stages[0] with {Dungeons=[dungeon]};
        var program=context.Program with {Stages=[stage0,context.Program.Stages[1]]};
        var dead=fixture.Run.Members[1] with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=0,DeathCycle=1};
        var run=fixture.Run with {Members=fixture.Run.Members.SetItem(1,dead).SetItem(0,fixture.Run.Members[0] with {Life=LocalRaidSharedMemberLife.Exited})};
        var runtime=context.Runtime! with {Runs=context.Runtime!.Runs.SetItem(run.PartyId,run),
            Reservation=context.Runtime.Reservation with {Program=program}};
        context=context with {Kind=LocalRaidSharedRuntimeEventKind.Clock,Program=program,Runtime=runtime,BeforeRun=null,ProposedRun=null,Tick=20,EvidenceId=Guid.NewGuid()};
        var planner=fixture.Services.CreatePlanner(context);var dependencies=fixture.Dependencies(planner);
        var plan=new StageRuntimeKernel().Plan(program,context.Stage,new(context.Stage.Scope,context.Stage.Version,20,context.EvidenceId,new StageClockFact()),dependencies);
        var result=fixture.Services.MaterializeExternal(context,plan,planner.Materialize(plan,dependencies));
        Check.Equal(110L,result.Mechanics.SharedSource!.MemberRetryUntilTicks[$"{dead.Identity.Uid}:g:2"]);
        Check.True(!result.Mechanics.SharedSource.MemberRetryUntilTicks.ContainsKey($"{fixture.Run.Members[0].Identity.Uid}:g:2"));
        var kickClear=fixture.Calculate(new StageKickDungeon(new(100),StageKickPolicy.Clear,fixture.At));
        Check.True(kickClear.Materialized.Mechanics.SharedSource!.MemberRetryUntilTicks.IsEmpty);
        await Task.CompletedTask;
    });
    private static Task BossDeath()=>With(async fixture=>
    {
        var current=fixture.Context;var phase=current.Program.Stages[0];
        var rule=new StageRule(0,new StageBossKilledEvent(300,fixture.At),[],[],fixture.At);
        var program=current.Program with {Stages=current.Program.Stages.SetItem(0,phase with {Rules=[rule]})};
        var dead=fixture.Run with {DeadActors=fixture.Run.DeadActors.Add(fixture.Run.ActorFirst)};
        var context=current with {Kind=LocalRaidSharedRuntimeEventKind.MonsterDeath,Program=program,
            BeforeRun=fixture.Run,ProposedRun=dead,Monster=fixture.Run.ActorFirst};
        Check.Equal((uint)300,((StageOwnerBossKilled)fixture.Services.Facts(context).Single()).Monster);
        Check.True(fixture.Services.Facts(context with {Program=current.Program}).IsEmpty);
        Check.Throws<InvalidDataException>(()=>fixture.Services.Facts(context with {ProposedRun=fixture.Run}));
        Check.Throws<InvalidDataException>(()=>fixture.Services.Facts(context with {BeforeRun=dead}));
        Check.Throws<InvalidDataException>(()=>fixture.Services.Facts(context with {ProposedRun=dead with {RunId=Guid.NewGuid()}}));
        await Task.CompletedTask;
    });
    private static Task EqualWrite()=>With(async fixture=>
    {
        var result=fixture.Calculate(new StageSetSymbol(fixture.Flag,StageSetOperation.AssignConstant,new StageConstantOperand(1),fixture.At));
        var projected=result.Materialized;var run=projected.Runs[fixture.Run.PartyId];
        Check.True(projected.Effects.OfType<LocalRaidSharedNativeSymbolEffect>().Any(effect=>effect.Symbol==fixture.Flag&&effect.Reassert));
        Check.Equal(fixture.Run.RunId,run.RunId);Check.Equal(fixture.Run.ActorFirst,run.ActorFirst);Check.Equal(fixture.Run.ActorHighWater,run.ActorHighWater);
        Check.True(run.DeadActors.IsEmpty);Check.True(run.Members.All(member=>member.Life==LocalRaidSharedMemberLife.Ready));
        Check.Equal(1,run.Source!.NativeSymbols[fixture.Flag.Key]);await Task.CompletedTask;
    });
    private static Task Kick()=>With(async fixture=>
    {
        var result=fixture.Calculate(new StageKickDungeon(new(100),StageKickPolicy.Clear,fixture.At));
        var run=result.Materialized.Runs[fixture.Run.PartyId];Check.True(run.Cleared);Check.Equal(LocalDungeonPhase.Idle,run.Phase);
        Check.True(run.Members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited));Check.True(run.DeadActors.IsEmpty);
        Check.Equal(fixture.Run.PartyId,run.PartyId);Check.Equal(fixture.Run.RunId,run.RunId);
        Check.True(result.Materialized.Effects.OfType<LocalRaidSharedKickEffect>().Any(effect=>effect.Policy==StageKickPolicy.Clear));
        Check.True(result.Materialized.Effects.OfType<LocalRaidSharedVmStepEffect>().Any());await Task.CompletedTask;
    });
    private static Task History()=>With(async fixture=>
    {
        var result=fixture.Calculate(new StageSetSymbol(fixture.Flag,StageSetOperation.AssignConstant,new StageConstantOperand(1),fixture.At));
        var before=result.Plan.OrderedRequests.OfType<LocalRaidSharedScriptEffect>().Single();
        var issuer=typeof(LocalRaidSharedScriptEffect).GetProperty("Issuer",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Check.True(issuer.GetValue(before) is not null);var frozen=LocalRaidSharedSourceServices.FreezeForPublication(result.Plan);
        Check.True(issuer.GetValue(frozen.OrderedRequests.OfType<LocalRaidSharedScriptEffect>().Single()) is null);
        Check.True(ReferenceEquals(result.Plan.After,frozen.After));
        bool rejected=false;try{result.Planner.Materialize(frozen,result.Dependencies);}catch(StageRuntimeException){rejected=true;}
        Check.True(rejected,"A detached historical plan is not new materialization authority");await Task.CompletedTask;
    });
    private static Task Intermission()=>With(async fixture=>
    {
        var context=fixture.Context;var source=context.Mechanics.SharedSource! with {PhaseDeadlineTick=1,NextPhaseAtTick=50};
        var runtime=context.Runtime! with {Stage=context.Stage with {Cleared=true},Mechanics=context.Mechanics with {SharedSource=source}};
        Check.Equal(50L,fixture.Services.NextDue(runtime)!.Value);await Task.CompletedTask;
    });
    private static Task DeathExpiry()=>With(async fixture=>
    {
        var context=fixture.Context;var dead=fixture.Run.Members[1] with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=0,DeathCycle=1};
        var run=fixture.Run with {Members=fixture.Run.Members.SetItem(1,dead)};
        var runtime=context.Runtime! with {Runs=context.Runtime!.Runs.SetItem(run.PartyId,run)};
        context=context with {Kind=LocalRaidSharedRuntimeEventKind.Clock,Runtime=runtime,BeforeRun=null,ProposedRun=null,Tick=20,EvidenceId=Guid.NewGuid()};
        LocalRaidSharedSourceMaterialization Clock(long tick)
        {
            var state=context with {Tick=tick,Runtime=runtime,EvidenceId=Guid.NewGuid()};
            var planner=fixture.Services.CreatePlanner(state);var dependencies=fixture.Dependencies(planner);
            var plan=new StageRuntimeKernel().Plan(state.Program,state.Stage,new(state.Stage.Scope,state.Stage.Version,tick,state.EvidenceId,new StageClockFact()),dependencies);
            return fixture.Services.MaterializeExternal(state,plan,planner.Materialize(plan,dependencies));
        }
        var partial=Clock(20);Check.Equal(LocalRaidSharedMemberLife.Dead,partial.Runs[run.PartyId].Members[1].Life);
        Check.True(!partial.Effects.OfType<LocalRaidSharedReturnEffect>().Any());Check.True(fixture.Services.NextDue(runtime) is null or >20);
        run=run with {Members=run.Members.SetItem(0,run.Members[0] with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=5,DeathCycle=1})};
        runtime=runtime with {Runs=runtime.Runs.SetItem(run.PartyId,run)};
        Check.Equal(25L,fixture.Services.NextDue(runtime)!.Value);Check.True(!Clock(24).Effects.OfType<LocalRaidSharedReturnEffect>().Any());
        var wiped=Clock(25);Check.Equal(2,wiped.Effects.OfType<LocalRaidSharedReturnEffect>().Count());
        Check.True(wiped.Runs[run.PartyId].Members.All(row=>row.Life==LocalRaidSharedMemberLife.Exited));await Task.CompletedTask;
    });
    private static Task ClosedSymbol()=>With(async fixture=>
    {
        var context=fixture.Context with {Kind=LocalRaidSharedRuntimeEventKind.SourceSymbol,
            SourceSymbol=new(new(fixture.Context.Stage.Scope.RaidId,1,1,fixture.Run.PartyId,fixture.Run.RunId,1,fixture.Context.Stage.Scope.SourceIdentity,fixture.Run.Prepared.Layout.ResourceHash),202,1,0,1)};
        bool rejected=false;try{fixture.Services.Facts(context);}catch(InvalidDataException){rejected=true;}
        Check.True(rejected);Check.True(fixture.Run.DeadActors.IsEmpty);await Task.CompletedTask;
    });
    private static Task SourceDeath()=>With(async fixture=>
    {
        var result=fixture.Calculate(new StageSetSymbol(new(1021,"KILL ALL CHARACTER"),StageSetOperation.AssignConstant,new StageConstantOperand(1),fixture.At));
        var run=result.Materialized.Runs[fixture.Run.PartyId];var effects=result.Materialized.Effects.OfType<LocalRaidSharedPlayerDeathEffect>().ToArray();
        Check.Equal(2,effects.Length);Check.True(run.DeadActors.IsEmpty);Check.Equal(fixture.Run.ActorFirst,run.ActorFirst);
        foreach(var member in run.Members)
        {
            Check.Equal(LocalRaidSharedMemberLife.Dead,member.Life);Check.Equal(0L,member.DeathAtTick!.Value);Check.Equal(1U,member.DeathCycle);
            var effect=effects.Single(effect=>effect.Member.Uid==member.Identity.Uid);
            Check.Equal(run.RunId,effect.Run.RunId);Check.Equal(member.Identity.Account,effect.Member.Account);
            Check.Equal(member.DeathCycle,effect.DeathCycle);Check.Equal(member.DeathAtTick.Value,effect.DeathAtTick);
        }
        await Task.CompletedTask;
    });
    private static Task MissingDeathSource()=>With(async fixture=>
    {
        var program=fixture.Context.Program;Check.True(fixture.Services.Supports(LocalRaidSharedRuntimeEventKind.Enter,program,fixture.Run.Prepared));
        var missing=program with {Common=program.Common with {PreludeOpaque=[]}};
        Check.True(!fixture.Services.Supports(LocalRaidSharedRuntimeEventKind.Enter,missing,fixture.Run.Prepared));
        Check.True(fixture.Context.Runtime!.History.IsEmpty);Check.True(fixture.Run.DeadActors.IsEmpty);await Task.CompletedTask;
    });
    private static async Task With(Func<Fixture,Task> body)
    {await using var fixture=new Fixture();await body(fixture);}
    private sealed class Idle:ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("Idle"));}
    private sealed class Catalog(StageProgram program,LocalRaidDungeonDefinition dungeon):ILocalRaidStageCatalog,ILocalRaidDungeonCatalog
    {
        public bool TryGetOrdinary(byte type,out StageProgram value){value=program;return type==3;}
        public bool TryGetOrdinary(byte type,byte phase,uint id,out LocalRaidDungeonDefinition value){value=dungeon;return type==3&&phase==0&&id==100;}
    }
    private sealed class Fixture:IAsyncDisposable
    {
        private readonly GameSession first=new(8,new Idle()),second=new(8,new Idle());
        public readonly StageSourceSpan At=new("shared-source-fixture.etc",1,100,new('A',64));
        public readonly StageSymbol Flag=new(202,"SLENIKON SPEED");
        public LocalRaidSharedRun Run {get;private set;}=null!;
        public LocalRaidSharedPlanningContext Context {get;private set;}=null!;
        public LocalRaidSharedSourceServices Services {get;private set;}=null!;
        public Fixture()=>Setup([]);
        private void Setup(ImmutableArray<StageAction> actions)
        {
            var source=new StageResourceIdentity(At.ResourcePath,new('B',64),new('C',64),At.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)};
            var hp=new StageSymbol(10,"100 DGN HP");
            StageDefinition Phase(byte phase)=>new(phase,"synthetic",new("fixture.img",0),null,[new(new(100+phase),null,new(hp,1),StageDungeonState.Open,1,null,null,null,null,At)],[],[],
                phase==0?[new StageRule(0,new StageMapEnteredEvent(new(99),At),[],actions,At)]:[],[],[],[],At);
            var declaredSymbols=ImmutableDictionary<string,StageSymbol>.Empty.Add(Flag.Name,Flag).Add(hp.Name,hp);
            foreach(var action in actions.OfType<StageSetSymbol>())declaredSymbols=declaredSymbols.SetItem(action.Target.Name,action.Target);
            var program=new StageProgram(3,source,declaredSymbols,
                new(2,[100,100],null,50,0,[0,0,0,0],null,8,2,1,[59,2],300,
                    [new("DIE IMPRISON TIME",Enumerable.Repeat<StageRawAtom>(new StageRawInteger(20,"20",1),5).ToImmutableArray(),At)]),
                new(null,[],[],[],[],[]),[Phase(0),Phase(1)],[]);
            Guid raidId=Guid.NewGuid();var scope=new StageExecutionScope(Guid.NewGuid(),1,raidId,3,0,1,StageRuntimeKernel.SourceIdentity(program));
            var identities=new[]{new LocalPlayerIdentity(first,"cloud:1",first.Id,1,21,1,50,50,1),new LocalPlayerIdentity(second,"cloud:2",second.Id,1,22,1,50,50,1)};
            var image=LocalRaidInitialization.Prepare(program,scope,[21,22],Guid.NewGuid(),0,new(2026,11,13,0,0,0,TimeSpan.Zero),1,1).Image;
            var stage=StageRuntimeKernel.Create(program,scope) with {Version=1,Symbols=ImmutableDictionary<int,int>.Empty.Add(hp.Key,1).Add(Flag.Key,1)};
            var mechanics=new LocalRaidMechanicsSnapshot(scope,[21,22]){SharedSource=new(scope,0,0,100,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
            var room=new LocalDungeonRoom(0,0,99,[new(300,100,3)]);var layout=new LocalDungeonDefinition(100,1,0,0,0,room)
                {Rooms=[room],ResourceHash=new('1',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            var dungeon=new LocalRaidDungeonDefinition(3,0,100,new('2',64),layout,null);
            var party=new LocalSharedRaidParty(Guid.NewGuid(),1,raidId,50,1,identities[0],identities.Select((identity,index)=>new LocalSharedRaidPartyMember(identity,(byte)index)).ToImmutableArray(),[],0,0,new('3',64),1);
            var raid=new LocalSharedRaid(raidId,1,50,50,3,LocalRaidPhase.Recruiting,[65],7,new('3',64),1,identities[0],identities.Select(identity=>new LocalSharedRaidMember(identity,"P",2,1,100,1,0,Guid.Empty,0)).ToImmutableArray());
            var lobby=new LocalRaidLobbyDefinition(3,50,95,1,new(59,1,0,0,5),new(59,2,0,0,5),1,2,1,8,false,false,raid.SourceHash){MaximumParties=2};
            Run=new(party.PartyId,1,1,identities[0],Guid.NewGuid(),dungeon,1,402,403,LocalDungeonPhase.Ready,room,1,true,false,
                identities.Select((identity,index)=>new LocalRaidSharedRunMember(identity,(byte)index,LocalRaidSharedMemberLife.Ready)).ToImmutableArray(),ImmutableHashSet<ushort>.Empty,ImmutableHashSet.Create(((byte)0,(byte)0)));
            var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,[party],lobby,program,image,stage,mechanics);
            var runtime=new LocalRaidSharedRuntime(raidId,1,1,LocalRaidSharedRuntimePhase.Running,reservation,stage,mechanics,new(1,0,image.ActivatedAtUtc,1),null,
                ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty.Add(Run.PartyId,Run),ImmutableHashSet<LocalPlayerIdentity>.Empty,[],2);
            Context=new(LocalRaidSharedRuntimeEventKind.MapEntered,program,stage,mechanics,runtime,Run,Run,identities[0],null,Guid.NewGuid(),0,image.ActivatedAtUtc,1);
            var catalog=new Catalog(program,dungeon);Services=new(catalog,catalog,_=>null,_=>null);
        }
        public StageRuntimeDependencies Dependencies(LocalRaidMechanicsPlanner planner)=>new(planner,LocalRaidClockUnits.LocalSeconds(Context.Program,1),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        public (LocalRaidMechanicsPlanner Planner,StageRuntimeDependencies Dependencies,StageExecutionPlan Plan,LocalRaidSharedSourceMaterialization Materialized) Calculate(StageAction action)
        {
            Setup([action]);var planner=Services.CreatePlanner(Context);var dependencies=Dependencies(planner);
            var plan=new StageRuntimeKernel().Plan(Context.Program,Context.Stage,new(Context.Stage.Scope,Context.Stage.Version,Context.Tick,Context.EvidenceId,new StageOwnerMapEntered(new(99))),dependencies);
            return(planner,dependencies,plan,Services.MaterializeExternal(Context,plan,planner.Materialize(plan,dependencies)));
        }
        public async ValueTask DisposeAsync(){await first.DisposeAsync();await second.DisposeAsync();}
    }
}
