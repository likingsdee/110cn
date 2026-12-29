using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class RaidMechanicsTests
{
    // Complete synthetic immutable inputs exercise the production consumers.
    // Actual owner authorization, SQL admission and UI are separate checks.
    private static readonly StageSourceSpan At=new("mechanics-fixture.etc",1,2,new('A',64));
    private static readonly StageMapId Map=new(999);
    private static StageProgram Program(byte type,params StageAction[] actions)
    {
        var symbols=Enumerable.Range(201,7).Zip(new[]{"SLENIKON HP","SLENIKON SPEED","SLENIKON FROM AREA","SLENIKON TO AREA",
            "SLENIKON ARRIVAL TIME","SLENIKON INVINCIBILITY","SLENIKON ARMOR LEVEL"},(key,name)=>new StageSymbol(key,name)).ToImmutableDictionary(s=>s.Name);
        var rule=new StageRule(0,new StageMapEnteredEvent(Map,At),[],actions.ToImmutableArray(),At);
        StageDefinition Stage(byte index)=>new(index,"fixture",new("fixture.img",0),null,[],[],[],index==0?[rule]:[],[],[],[],At);
        var raw=ImmutableArray.CreateBuilder<StageRawRow>();raw.Add(new("SANITY GAUGE",[],At));
        foreach(var (tag,values) in new (string,int[])[]{("START",[100]),("START MAX",[100]),("LIMIT EXPAND MAX",[130]),
            ("THRONE OF THE CHAOS ENTER LIMIT",[80]),("RETURN VILLAGE",[10]),("REVIVAL COIN",[50]),("EGO IN CHAOS MAP CLEAR",[50]),
            ("SANITY HEAL BUFF",[5,5,300]),("SANITY HEAL BUFF ALWAYS",[5,5]),("EGO IN CHAOS MAP TIME",[32]),
            ("SPECIAL EGO IN CHAOS MAP TIME",[30]),("EGO IN CHAOS MAP RETURN MERCY TIME",[5000]),("EGO IN VICTIM MONSTER INDEX",[107002246]),
            ("EGO OUT VICTIM MONSTER INDEX",[107002247]),("SPECIAL EGO IN VICTIM MONSTER INDEX",[107002258]),
            ("SANITY HEAL BUFF GUIDE",[5,10,1800]),("SANITY HEAL BUFF ALWAYS GUIDE",[5,10])})
            raw.Add(new(tag,values.Select(v=>(StageRawAtom)new StageRawInteger(v,v.ToString(System.Globalization.CultureInfo.InvariantCulture),2)).ToImmutableArray(),At));
        raw.Add(new("/SANITY GAUGE",[],At));
        return new(type,new(At.ResourcePath,new('B',64),new('C',64),At.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)},symbols,
            new(2,[1800,1200],null,0,0,[0,0,0,0],null,12,3,1,[98,2],300,[]),
            new(type==3?new(10000,[2,17],1300,2000,0,[6000,2000],[],At):null,[],[],type==7?raw.ToImmutable():[],[],[]),[Stage(0),Stage(1)],[]);
    }
    private static StageExecutionState Before(StageProgram p)=>StageRuntimeKernel.Create(p,new(Guid.NewGuid(),1,Guid.NewGuid(),p.RaidType,0,1,
        StageRuntimeKernel.SourceIdentity(p))) with {Version=41};
    private static StageRuntimeDependencies Dependencies(LocalRaidMechanicsPlanner planner)=>new(planner,null,[StageMechanic.AuthoritativeDungeonEvents]);
    private static StageExecutionPlan Run(StageProgram p,StageExecutionState b,LocalRaidMechanicsPlanner planner,long tick=0)
        =>new StageRuntimeKernel().Plan(p,b,new(b.Scope,b.Version,tick,planner.EvidenceId,new StageOwnerMapEntered(Map)),Dependencies(planner));
    private static void Reject(Action body)
    {try{body();}catch(StageRuntimeException error){Check.Equal("InvalidDomainPlan",error.Code);return;}throw new Exception("Expected invalid domain plan");}
    private static (StageExecutionState Stage,LocalRaidMechanicsSnapshot Mechanics) Ship(StageProgram p)
    {
        var b=Before(p);var policy=PreyShipPolicy.LocalPerSecondRingV1(1);
        var plan=PreyShipPlanner.Initialize(PreyShipDefinition.Freeze(p),b.Scope,new(0,1000),policy,new(false,PreyShipHpSeed.Maximum));
        b=b with {Symbols=plan.Deltas.ToImmutableDictionary(d=>d.Key,d=>d.After).Add(202,15)};
        return(b,new(b.Scope,[23],Ship:plan.After));
    }
    private static void OzmaAltarTimers()
    {
        var altar=new StageDungeonId(100000598);
        var other=new StageDungeonId(100000601);
        StageTimerKey Key(int kind)=>new(StageTimerFamily.Ordinary,kind,altar.Value);
        StageDungeonDefinition Dungeon(StageDungeonId id)=>new(id,null,null,StageDungeonState.Open,1,null,null,null,null,At);
        var otherKey=new StageTimerKey(StageTimerFamily.Ordinary,3,other.Value);
        var source=Program(7,new StageSetDungeonState(altar,StageDungeonState.Closed,At),
            new StageReserveDungeonState(altar,StageDungeonState.Open,90,At),
            new StageSetTimer(Key(1),90,At),new StageSetTimer(Key(3),30,At),new StageSetTimer(Key(4),35,At),
            new StageSetTimer(otherKey,30,At));
        var phase=source.Stages[0];
        var expires=new StageRule(1,new StageTimerEndedEvent(Key(3),At),[],
            [new StageSetDungeonState(other,StageDungeonState.Closed,At)],At);
        source=source with {Stages=[phase with {Dungeons=[Dungeon(altar),Dungeon(other)],Rules=phase.Rules.Add(expires)},
            source.Stages[1] with {Dungeons=[Dungeon(other)]}]};
        foreach(var (mode,solo) in new[]{(LocalRaidMode.Normal,true),(LocalRaidMode.Normal,false),(LocalRaidMode.Guide,true)})
        {
            var p=source with {Mode=mode};
            bool extend=mode==LocalRaidMode.Normal;
            var state=Before(p);
            var snapshot=new LocalRaidMechanicsSnapshot(state.Scope,solo?[23]:[23,24]);
            const long hz=1000,start=123000;
            var clock=LocalRaidClockUnits.LocalSeconds(p,hz);
            StageExecutionPlan Step(StageOwnerFact fact,int seconds)
            {
                var planner=new LocalRaidMechanicsPlanner(p,state,snapshot,Guid.NewGuid(),hz,1000+seconds);
                var deps=Dependencies(planner) with {ClockUnits=clock};
                var plan=new StageRuntimeKernel().Plan(p,state,new(state.Scope,state.Version,start+seconds*hz,planner.EvidenceId,fact),deps);
                snapshot=planner.Materialize(plan,deps);
                state=plan.After;
                return plan;
            }
            var opened=Step(new StageOwnerMapEntered(Map),0);
            int seconds=extend?180:30;
            Check.Equal(start+seconds*hz,state.Timers[Key(3)].DueTick);
            Check.Equal(state.Timers[Key(3)],opened.OrderedRequests.OfType<StageTimerScheduledRequest>().Single(x=>x.Timer.Key==Key(3)).Timer);
            Check.Equal(start+(seconds+5)*hz,state.Timers[Key(4)].DueTick);
            Check.Equal(start+(extend?180:90)*hz,state.Timers[Key(1)].DueTick);
            Check.Equal(state.Timers[Key(1)].DueTick,state.DeferredStates.Single().DueTick);
            Check.Equal(start+30*hz,state.Timers[otherKey].DueTick);
            var vulnerable=state with {Symbols=state.Symbols.SetItem(207,0)};
            Check.True(LocalRaidSharedSourceServices.KhazanWindow(vulnerable,start+(seconds-1)*hz));
            Check.True(!LocalRaidSharedSourceServices.KhazanWindow(vulnerable,start+seconds*hz));
            Check.True(!LocalRaidSharedSourceServices.KhazanWindow(vulnerable with {Symbols=vulnerable.Symbols.SetItem(207,1)},start+hz));
            Check.True(!LocalRaidSharedSourceServices.KhazanWindow(vulnerable with {Timers=vulnerable.Timers.Remove(Key(3))},start+hz));
            Step(new StageClockFact(),seconds-1);
            Check.Equal(StageDungeonState.Closed,state.Dungeons[altar]);
            Check.Equal(StageDungeonState.Open,state.Dungeons[other]);
            Step(new StageClockFact(),seconds);
            Check.Equal(StageDungeonState.Closed,state.Dungeons[other]);
            Check.Equal(extend?StageDungeonState.Open:StageDungeonState.Closed,state.Dungeons[altar]);
            Step(new StageClockFact(),extend?185:90);
            Check.Equal(StageDungeonState.Open,state.Dungeons[altar]);
            Check.True(state.Timers.IsEmpty && state.DeferredStates.IsEmpty);
        }
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var cases=new List<(string,Action)>();
        cases.Add(("Ozma altar keeps Khazan vulnerable for 180 seconds solo and in parties, guide timers stay native",OzmaAltarTimers));
        cases.Add(("Raid mechanic coverage includes the declared next phase without authorizing its current execution",()=>{
            var init=new StageOzmaInitSanity(100,At);var future=new StageOzmaSanityFullRecovery(At with {StartLine=3,EndLine=4});
            var p=Program(7,init);
            var later=p.Stages[1] with {Rules=[new StageRule(0,new StageMapEnteredEvent(Map,At),[],[future],At)]};
            p=p with {Stages=p.Stages.SetItem(1,later)};var b=Before(p);
            var sanity=OzmaSanityPlanner.Create(OzmaSanityDefinition.Freeze(p),b.Scope,[23],0,OzmaSanityPolicy.LocalSeconds());
            var planner=new LocalRaidMechanicsPlanner(p,b,new(b.Scope,[23],Sanity:sanity),Guid.NewGuid(),1,1000);
            Check.True(planner.CanPlan(future));
            var context=new StageDomainPlanningContext(b.Scope,b.Version,0,b.Symbols,b.Dungeons,null);
            Reject(()=>planner.Plan(context,future,default));
            Check.Equal(0L,sanity.Version);
        }));
        cases.Add(("Raid sanity domain uses the preceding action result in one VM plan",()=>{
            var p=Program(7,new StageOzmaInitSanity(100,At),new StageOzmaSetSanityMax(30,At),new StageOzmaSanityFullRecovery(At));
            var b=Before(p);var sanity=OzmaSanityPlanner.Create(OzmaSanityDefinition.Freeze(p),b.Scope,[23],0,OzmaSanityPolicy.LocalSeconds());
            var before=new LocalRaidMechanicsSnapshot(b.Scope,[23],Sanity:sanity);var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);
            var plan=Run(p,b,planner);var materialized=planner.Materialize(plan,Dependencies(planner));
            Check.Equal(42L,plan.After.Version);Check.Equal(3L,materialized.Sanity!.Version);
            Check.Equal(130,materialized.Sanity.Members[23].Max);Check.Equal(130,materialized.Sanity.Members[23].Current);
            var effects=plan.OrderedRequests.OfType<LocalRaidSanityEffect>().ToArray();
            Check.Equal(3,effects.Length);Check.Equal("0,1,2",string.Join(',',effects.Select(e=>e.Plan.ExpectedVersion)));
            Check.Equal("1,2,3",string.Join(',',effects.Select(e=>e.Plan.After.Version)));
            Check.Equal(0L,before.Sanity!.Version);Check.Equal(100,before.Sanity.Members[23].Current);
        }));
        cases.Add(("Raid domain rejects foreign phase source version and roster prefixes",()=>{
            var init=new StageOzmaInitSanity(100,At);var p=Program(7,init);var b=Before(p);
            var sanity=OzmaSanityPlanner.Create(OzmaSanityDefinition.Freeze(p),b.Scope,[23],0,OzmaSanityPolicy.LocalSeconds());
            var before=new LocalRaidMechanicsSnapshot(b.Scope,[23],Sanity:sanity);
            var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);
            var context=new StageDomainPlanningContext(b.Scope,b.Version,0,b.Symbols,b.Dungeons,null);
            var effect=(LocalRaidSanityEffect)planner.Plan(context,init,default)[0];
            foreach(var invalid in new[]{effect with {StageVersion=42},effect with {Scope=b.Scope with {PhaseGeneration=2}},effect with {BindingIdentity="other"}})
                Reject(()=>planner.Plan(context with {PlannedDomainRequests=ImmutableList.Create<StageRuntimeDomainRequest>(invalid)},init,default));
            Reject(()=>new LocalRaidMechanicsPlanner(p,b,before with {Members=[ushort.MaxValue]},Guid.NewGuid(),1,1000));
            Reject(()=>new LocalRaidMechanicsPlanner(p,b,before with {Scope=b.Scope with {SourceIdentity=new('F',64)}},Guid.NewGuid(),1,1000));
            var duplicate=ImmutableList.Create<StageRuntimeDomainRequest>(effect,effect);
            Reject(()=>planner.Plan(context with {PlannedDomainRequests=duplicate},init,default));
            var symbol=p.Symbols["SLENIKON HP"];
            var mixed=ImmutableList.Create<StageRuntimeDomainRequest>(new StageDomainSymbolValueRequest(symbol,0,1,planner.Identity),effect);
            var next=(LocalRaidSanityEffect)planner.Plan(context with {Symbols=context.Symbols.SetItem(symbol.Key,1),PlannedDomainRequests=mixed},init,default)[0];
            Check.Equal(1L,next.Before.Version);Check.Equal(2L,next.Plan.After.Version);
            var plan=Run(p,b,planner);
            foreach(var invalid in new[]{effect with {Plan=effect.Plan with {After=effect.Plan.After with {DefinitionIdentity=new('F',64)}}},
                effect with {Plan=effect.Plan with {After=effect.Plan.After with {Roster=[24]}}}})
                Reject(()=>planner.Materialize(plan with {OrderedRequests=ImmutableArray.Create<StageRuntimeRequest>(invalid)},Dependencies(planner)));
            Check.Equal(0L,sanity.Version);
        }));
        cases.Add(("Raid ship protection and movement read the same ordered stage context",()=>{
            var p=Program(3,new StageSetSymbol(new(206,"SLENIKON INVINCIBILITY"),StageSetOperation.AssignConstant,new StageConstantOperand(1),At),new StagePreySlenikon(At));
            var (b,before)=Ship(p);var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);
            var plan=Run(p,b,planner);var next=planner.Materialize(plan,Dependencies(planner));
            Check.Equal(true,next.Ship!.Invincible);Check.Equal(2L,next.Ship.Version);
            Check.Equal(301,next.Ship.FromArea);Check.Equal(302,next.Ship.ToArea);Check.Equal(1015L,next.Ship.ArrivalUnixSeconds);
            Check.Equal(1,plan.After.Symbols[206]);Check.Equal(301,plan.After.Symbols[203]);Check.Equal(302,plan.After.Symbols[204]);Check.Equal(1015,plan.After.Symbols[205]);
            Check.Equal(false,before.Ship!.Invincible);Check.Equal(0L,before.Ship.Version);
        }));
        cases.Add(("Raid ship calculated clock HP is visible to the same VM",()=>{
            var p=Program(3,new StagePreySlenikon(At));var (b,before)=Ship(p);
            var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1005);var plan=Run(p,b,planner,5);
            var next=planner.Materialize(plan,Dependencies(planner));Check.Equal(9990,next.Ship!.Hp);Check.Equal(9990,plan.After.Symbols[201]);
            Check.Equal(1,plan.OrderedRequests.OfType<StageDomainSymbolValueRequest>().Count(r=>r.Symbol.Key==201));Check.Equal(10000,b.Symbols[201]);
        }));
        cases.Add(("Raid mechanics reject divergent VM values and invalid protection",()=>{
            var p=Program(3,new StagePreySlenikon(At));var (b,before)=Ship(p);var stale=b with {Symbols=b.Symbols.SetItem(201,7)};
            var planner=new LocalRaidMechanicsPlanner(p,stale,before,Guid.NewGuid(),1,1000);Reject(()=>Run(p,stale,planner));Check.Equal(10000,before.Ship!.Hp);
            var invalid=Program(3,new StageSetSymbol(new(206,"SLENIKON INVINCIBILITY"),StageSetOperation.AssignConstant,new StageConstantOperand(2),At));
            var (other,otherBefore)=Ship(invalid);var invalidPlanner=new LocalRaidMechanicsPlanner(invalid,other,otherBefore,Guid.NewGuid(),1,1000);
            Reject(()=>Run(invalid,other,invalidPlanner));Check.Equal(false,otherBefore.Ship!.Invincible);
        }));
        cases.Add(("Raid mechanics keep protection and VM aligned when clock damage is fatal",()=>{
            var p=Program(3,new StageSetSymbol(new(206,"SLENIKON INVINCIBILITY"),StageSetOperation.AssignConstant,new StageConstantOperand(1),At));
            var (b,before)=Ship(p);before=before with {Ship=before.Ship! with {Hp=2,ArmorRaw=2}};
            b=b with {Symbols=b.Symbols.SetItem(201,2).SetItem(207,2)};
            var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1001);
            var plan=Run(p,b,planner,1);var next=planner.Materialize(plan,Dependencies(planner));
            Check.Equal(0,next.Ship!.Hp);Check.Equal(1,plan.After.Symbols[206]);Check.Equal(true,next.Ship.Invincible);
            Check.Equal(1,plan.OrderedRequests.OfType<LocalRaidShipEffect>().Count(e=>e.Plan.Failure is not null));
            Check.Equal(false,before.Ship!.Invincible);Check.Equal(2,before.Ship.Hp);
        }));
        cases.Add(("Raid mechanics bind materialization to the current owner evidence",()=>{
            var p=Program(3,new StagePreySlenikon(At));var (b,before)=Ship(p);
            var original=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);var plan=Run(p,b,original);
            var other=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);
            Reject(()=>other.Materialize(plan,Dependencies(other)));Check.Equal(0L,before.Ship!.Version);
        }));
        cases.Add(("Raid partial mechanics do not authorize spawn or other registry publication",()=>{
            var p=Program(3,new StagePreySlenikon(At));var (b,before)=Ship(p);
            var planner=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);var plan=Run(p,b,planner);
            var other=new LocalRaidMechanicsPlanner(p,b,before,Guid.NewGuid(),1,1000);Reject(()=>other.Materialize(plan,Dependencies(planner)));
            Check.Equal(false,planner.CoversMechanic(StageMechanic.PreySpawn));Check.Equal(false,planner.SupportsDungeonTypeCounts);
            var missing=Program(3,new StagePreySpawn(4993,At));var (missingStage,missingBefore)=Ship(missing);
            var partial=new LocalRaidMechanicsPlanner(missing,missingStage,missingBefore,Guid.NewGuid(),1,1000);
            Check.Equal(false,StageRuntimeKernel.Preflight(missing,Dependencies(partial)).Ready);
            Check.Equal(0L,before.Ship!.Version);
        }));
        foreach(var (name,test) in cases)yield return(name,()=>{test();return Task.CompletedTask;});
        foreach(var formCase in SirocoCases())yield return formCase;
    }
}
