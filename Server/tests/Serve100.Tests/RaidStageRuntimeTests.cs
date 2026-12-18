using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic internal facts and fixture-only domain plans. These tests do not
// authorize client reports, gameplay domain effects or asset rewards.
internal static partial class RaidStageRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var tests=new List<(string Name,Action Body)>();
        var at=new StageSourceSpan("synthetic.etc",1,1,new string('C',64));
        StageSymbol flag=new(1,"fixture flag"),x=new(2,"fixture x"),y=new(3,"fixture y"),z=new(4,"fixture z");
        StageDungeonId dungeon=new(101);
        StageTimerKey ordinary=new(StageTimerFamily.Ordinary,500,13),raid=new(StageTimerFamily.Raid,500,13);
        StageSetSymbol Set(StageSymbol s,int v)=>new(s,StageSetOperation.AssignConstant,new StageConstantOperand(v),at);
        StageSetSymbol Add(StageSymbol s,int v)=>new(s,StageSetOperation.Add,new StageConstantOperand(v),at);
        StageSymbolComparison Eq(StageSymbol s,int v)=>new(s,StageComparison.Equal,v,at);
        StageRule R(StageEvent? e,StagePredicate[] p,params StageAction[] a)=>new(0,e,p.ToImmutableArray(),a.ToImmutableArray(),at);
        StageSymbolChangedEvent Changed(StageSymbol s)=>new(s,at);
        StageProgram P(params StageRule[] rules)
        {
            var d=new StageDungeonDefinition(dungeon,"arena",new(x,9999),StageDungeonState.Open,1,null,null,null,null,at);
            var typed=rules.Select((r,i)=>r with {Ordinal=i}).ToImmutableArray();
            var stage=new StageDefinition(0,"Synthetic",new("fixture.img",0),null,[d],[],[],typed,
                typed.Where(r=>r.EventFilter is null).Select(r=>r.Ordinal).ToImmutableArray(),[],ImmutableHashSet<StageMechanic>.Empty,at);
            return new(3,new("synthetic.etc",new string('A',64),new string('B',64),"synthetic.etc.symbol",new string('D',64),new string('E',64)),
                new[]{flag,x,y,z}.ToImmutableDictionary(s=>s.Name),
                new(2,[100,100],null,0,0,[0,0,0,0],null,12,null,1,[1,2],300,[]),new(null,[],[],[],[],[]),[stage],ImmutableHashSet<StageMechanic>.Empty);
        }
        StageRuntimeDependencies Dependencies(FixtureDomain? domain=null,IStageRuntimeClockUnits? units=null)=>new(domain??new FixtureDomain(),units??new FixtureUnits(),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        StageExecutionState Before(StageProgram p)=>StageRuntimeKernel.Create(p,new(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),3,0,1,StageRuntimeKernel.SourceIdentity(p)));
        StageExecutionPlan Plan(StageProgram p,StageExecutionState before,StageOwnerFact? fact=null,long now=0,StageRuntimeDependencies? deps=null,StageRuntimeLimits? limits=null,CancellationToken token=default)
            =>new StageRuntimeKernel().Plan(p,before,new(before.Scope,before.Version,now,Guid.NewGuid(),fact??new StageActivationFact()),deps??Dependencies(),limits,token);
        int Value(StageExecutionState state,StageSymbol s)=>state.Symbols.GetValueOrDefault(s.Key);
        void Equal<T>(T wanted,T actual)=>Check.Equal(wanted,actual);
        void Reject(string code,Action body) {try{body();}catch(StageRuntimeException error){Equal(code,error.Code);return;}throw new Exception("expected rejection "+code);}
        void AddTest(string name,Action body)=>tests.Add((name,body));
        AddTest("Ozma Guide clear cleanup executes resets before the terminal publication",()=>{
            var p=P(R(null,[],new StageClearPhase(at),new StageResetTimer(ordinary,at),new StageResetTimer(raid,at))) with {RaidType=7,Mode=LocalRaidMode.Guide};
            var scope=Before(P()).Scope with {RaidType=7,SourceIdentity=StageRuntimeKernel.SourceIdentity(p)};
            var before=StageRuntimeKernel.Create(p,scope);
            var plan=Plan(p,before);
            Check.True(plan.After.Cleared);Check.True(plan.After.Timers.IsEmpty);Equal(3,plan.Actions.Length);
            Check.True(plan.Actions[0].Action is StageClearPhase);Check.True(plan.Actions.Skip(1).All(value=>value.Action is StageResetTimer));
            Equal(ordinary,((StageTimerResetRequest)plan.OrderedRequests[0]).Key);Equal(raid,((StageTimerResetRequest)plan.OrderedRequests[1]).Key);
            Check.True(plan.OrderedRequests[^1] is StagePhaseClearedRequest);
            Check.True(!StageRuntimeKernel.Preflight(p with {Mode=LocalRaidMode.Normal},Dependencies()).Ready);
            var invalid=p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=[R(null,[],new StageClearPhase(at),Set(flag,1))]})};
            Check.True(!StageRuntimeKernel.Preflight(invalid,Dependencies()).Ready);
        });
        AddTest("source boss death owner fact matches its template and never a dungeon clear",()=>{
            var p=P(R(new StageBossKilledEvent(109010898,at),[],Set(flag,1)));var before=Before(p);
            Equal(1,Value(Plan(p,before,new StageOwnerBossKilled(109010898)).After,flag));
            Equal(0,Value(Plan(p,before,new StageOwnerBossKilled(109010899)).After,flag));
            Equal(0,Value(Plan(p,before,new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,dungeon)).After,flag));
            Reject("InvalidFact",()=>Plan(p,before,new StageOwnerBossKilled(0)));
        });
        AddTest("guarded pure initialization and derived symbol event",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),Set(x,5)),R(Changed(x),[],Set(y,7)));var before=Before(p);var plan=Plan(p,before);
            Equal(1,Value(plan.After,flag));Equal(5,Value(plan.After,x));Equal(7,Value(plan.After,y));Equal(0,before.Symbols.Count);
            Equal(3,plan.Actions.Length);Equal(0,Plan(p,plan.After).Actions.Length);
        });
        AddTest("all predicates AND and event filtering",()=>{
            var p=P(R(Changed(x),[Eq(y,1),Eq(z,1)],Set(flag,1)));var b=Before(p);var n=Plan(p,b,new StageOwnerSymbolValue(x,1));Equal(0,Value(n.After,flag));
            Equal(0,Plan(p,n.After,new StageOwnerSymbolValue(z,1)).Actions.Length);
        });
        AddTest("derived events FIFO while actions stay in source order",()=>{
            var p=P(R(Changed(x),[],Set(y,1),Set(z,2)),R(Changed(y),[],Set(flag,1)),R(Changed(z),[],Set(flag,2)));
            var plan=Plan(p,Before(p),new StageOwnerSymbolValue(x,1));Equal("0,0,1,2",string.Join(',',plan.Actions.Select(a=>a.RuleOrdinal)));Equal(2,Value(plan.After,flag));
        });
        AddTest("unchanged assignment emits no repeated change",()=>{
            var p=P(R(Changed(x),[],Set(x,1)));var plan=Plan(p,Before(p),new StageOwnerSymbolValue(x,1));Equal(1,plan.Actions.Length);Equal(1,plan.ProcessedEvents);
        });
        AddTest("unchanged script write still receives explicit domain classification",()=>{
            var p=P(R(Changed(x),[],Set(x,1)));var n=Plan(p,Before(p),new StageOwnerSymbolValue(x,1));
            Equal(1,n.OrderedRequests.OfType<StageStorageOnlySymbolRequest>().Count());Equal(1,n.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());Equal(1,n.ProcessedEvents);
        });
        AddTest("SET symbol RHS ASSIGN SUB use current ordered values",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),Set(x,10),Set(y,3),new StageSetSymbol(x,StageSetOperation.Subtract,new StageSymbolOperand(y),at),new StageAssignSymbol(z,x,at),new StageSubtractSymbol(z,y,at)));
            var n=Plan(p,Before(p)).After;Equal(7,Value(n,x));Equal(4,Value(n,z));
        });
        AddTest("dungeon changes emit typed state event",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetDungeonState(dungeon,StageDungeonState.Closed,at)),R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],Set(x,1)));
            var plan=Plan(p,Before(p));Equal(StageDungeonState.Closed,plan.After.Dungeons[dungeon]);Equal(1,Value(plan.After,x));
        });
        AddTest("timer reset and families preserve raw duration and keys",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,7,at),new StageSetTimer(raid,7,at),new StageResetTimer(ordinary,at)),R(new StageTimerEndedEvent(raid,at),[],Set(x,9)));
            var first=Plan(p,Before(p),now:10);Equal(1,first.After.Timers.Count);Equal(7,first.After.Timers[raid].RawDuration);Equal(87L,first.After.Timers[raid].DueTick);
            Equal(0,Value(Plan(p,first.After,new StageClockFact(),86).After,x));var due=Plan(p,first.After,new StageClockFact(),87);Equal(9,Value(due.After,x));Equal(0,due.After.Timers.Count);
        });
        AddTest("reset invalidates an already queued expiry",()=>{
            var other=new StageTimerKey(StageTimerFamily.Ordinary,500,14);
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,1,at),new StageSetTimer(other,1,at)),R(new StageTimerEndedEvent(ordinary,at),[],new StageResetTimer(other,at)),R(new StageTimerEndedEvent(other,at),[],Set(x,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),3);Equal(0,Value(due.After,x));Equal(0,due.After.Timers.Count);
        });
        AddTest("deferred state uses injected conversion and generates state event",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,4,at)),R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],Set(x,2)));
            var first=Plan(p,Before(p));Equal(20L,first.After.DeferredStates[0].DueTick);Equal(4,first.After.DeferredStates[0].RawDelay);
            Equal(StageDungeonState.Open,Plan(p,first.After,new StageClockFact(),19).After.Dungeons[dungeon]);Equal(2,Value(Plan(p,first.After,new StageClockFact(),20).After,x));
        });
        AddTest("same-due earlier reserved state can reset later timer",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,3,at),new StageSetTimer(ordinary,5,at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],new StageResetTimer(ordinary,at),Add(x,1)),R(new StageTimerEndedEvent(ordinary,at),[],Add(y,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),15);
            Equal(1,Value(due.After,x));Equal(0,Value(due.After,y));Equal("1,1",string.Join(',',due.Actions.Select(a=>a.RuleOrdinal)));
        });
        AddTest("earlier-due reserved state can reset later-due timer in one tick",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,1,at),new StageSetTimer(ordinary,2,at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],new StageResetTimer(ordinary,at),Add(x,1)),R(new StageTimerEndedEvent(ordinary,at),[],Add(y,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),6);
            Equal(1,Value(due.After,x));Equal(0,Value(due.After,y));Equal("1,1",string.Join(',',due.Actions.Select(a=>a.RuleOrdinal)));
        });
        AddTest("same-due earlier timer still runs before later reserved state",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,5,at),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,3,at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],new StageResetTimer(ordinary,at),Add(x,1)),R(new StageTimerEndedEvent(ordinary,at),[],Add(y,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),15);
            Equal(1,Value(due.After,x));Equal(1,Value(due.After,y));Equal("2,1,1",string.Join(',',due.Actions.Select(a=>a.RuleOrdinal)));
        });
        AddTest("earlier-due timer still runs before later reserved state",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,3,at),new StageSetTimer(ordinary,2,at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],new StageResetTimer(ordinary,at),Add(x,1)),R(new StageTimerEndedEvent(ordinary,at),[],Add(y,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),15);
            Equal(1,Value(due.After,x));Equal(1,Value(due.After,y));Equal("2,1,1",string.Join(',',due.Actions.Select(a=>a.RuleOrdinal)));
        });
        AddTest("scheduled state event stays at its position while derived symbol stays FIFO",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageReserveDungeonState(dungeon,StageDungeonState.Hidden,3,at),new StageSetTimer(ordinary,5,at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],Set(x,1)),R(new StageTimerEndedEvent(ordinary,at),[],Set(y,1)),R(Changed(x),[],Set(z,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),15);
            Equal("1,2,3",string.Join(',',due.Actions.Select(a=>a.RuleOrdinal)));Equal(1,due.OrderedRequests.OfType<StageDungeonStateChangedRequest>().Count());
        });
        AddTest("clear occurs once and discards pending timers",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,1,at),new StageClearPhase(at)));var first=Plan(p,Before(p));Equal(true,first.After.Cleared);Equal(0,first.After.Timers.Count);
            var replay=Plan(p,first.After,new StageClockFact(),99);Equal(0,replay.OrderedRequests.Length);Equal(true,replay.IgnoredAfterClear);Equal(first.After,replay.After);
        });
        AddTest("scope owner epoch raid generation source and version are fenced",()=>{
            var p=P();var b=Before(p);var scopes=new[]{b.Scope with {Owner=Guid.NewGuid()},b.Scope with {Epoch=2},b.Scope with {RaidId=Guid.NewGuid()},b.Scope with {PhaseGeneration=2},b.Scope with {SourceIdentity="other"}};
            foreach(var scope in scopes)Reject("ScopeMismatch",()=>new StageRuntimeKernel().Plan(p,b,new(scope,0,0,Guid.NewGuid(),new StageActivationFact()),Dependencies()));
            Reject("VersionMismatch",()=>new StageRuntimeKernel().Plan(p,b,new(b.Scope,9,0,Guid.NewGuid(),new StageActivationFact()),Dependencies()));
        });
        AddTest("program replacement rejects old source-bound snapshot",()=>{
            var p=P();var b=Before(p);var changed=p with {Source=p.Source with {RuleEntrySha256=new string('F',64)}};Reject("SourceMismatch",()=>Plan(changed,b));
        });
        AddTest("arithmetic overflow returns no partial plan",()=>{
            var p=P(R(Changed(x),[],Add(x,1)));var b=Before(p);Reject("ArithmeticOverflow",()=>Plan(p,b,new StageOwnerSymbolValue(x,int.MaxValue)));Equal(0,b.Symbols.Count);
        });
        AddTest("event cycle fails at bound with immutable before",()=>{
            var p=P(R(Changed(x),[],Add(y,1)),R(Changed(y),[],Add(x,1)));var b=Before(p);Reject("EventLimit",()=>Plan(p,b,new StageOwnerSymbolValue(x,1),limits:new(MaximumEvents:8)));Equal(0,b.Symbols.Count);
        });
        AddTest("missing special mechanic refuses before planning",()=>{
            var p=P(R(null,[],new StageSubtractMax(x,y,z,flag,at)));Equal(false,StageRuntimeKernel.Preflight(p,Dependencies()).Ready);Reject("Preflight",()=>Plan(p,Before(p)));
        });
        AddTest("script symbol effects require explicit registered binding",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1)));var d=new StageRuntimeDependencies(null,new FixtureUnits(),ImmutableHashSet<StageMechanic>.Empty);Equal(false,StageRuntimeKernel.Preflight(p,d).Ready);Reject("Preflight",()=>Plan(p,Before(p),deps:d));
        });
        AddTest("empty domain plan cannot claim action implemented",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1)));var b=Before(p);Reject("EmptyDomainPlan",()=>Plan(p,b,deps:Dependencies(new FixtureDomain{EmptyPlan=true})));Equal(0,b.Symbols.Count);
        });
        AddTest("occupancy condition requires domain snapshot and query",()=>{
            var p=P(R(null,[new StageDungeonTypeInCountEquals("arena",2,at),Eq(flag,0)],Set(flag,1)));
            Equal(false,StageRuntimeKernel.Preflight(p,Dependencies()).Ready);var plan=Plan(p,Before(p),deps:Dependencies(new FixtureDomain{Counts=true}));Equal(1,Value(plan.After,flag));
        });
        AddTest("kick is actual typed domain plan and not invented kick event",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageKickDungeon(dungeon,StageKickPolicy.NoPenalty,at)),R(new StageDungeonEvent(StageDungeonEventKind.KickedOut,dungeon,at),[],Set(x,1)));
            Equal(false,StageRuntimeKernel.Preflight(p,Dependencies()).Ready);var d=Dependencies(new FixtureDomain{Kicks=true});var first=Plan(p,Before(p),deps:d);
            Equal(1,first.OrderedRequests.OfType<FixtureKickPlan>().Count());Equal(0,Value(first.After,x));Equal(1,Value(Plan(p,first.After,new StageOwnerDungeonOccurrence(StageDungeonEventKind.KickedOut,dungeon),deps:d).After,x));
        });
        AddTest("authority coverage is required and no wire fact type exists",()=>{
            var p=P(R(new StageDungeonEvent(StageDungeonEventKind.Cleared,dungeon,at),[],Set(x,1)));var deps=Dependencies() with {AuthoritativeInputs=ImmutableHashSet<StageMechanic>.Empty};Equal(false,StageRuntimeKernel.Preflight(p,deps).Ready);
            Equal(null,typeof(StageExecutionInput).GetProperty("Scope")!.SetMethod);
        });
        AddTest("cancelled call yields no plan",()=>{
            var p=P(R(null,[],Set(x,1)));var b=Before(p);using var cancel=new CancellationTokenSource();cancel.Cancel();
            try{Plan(p,b,token:cancel.Token);throw new Exception("accepted cancellation");}catch(OperationCanceledException){}Equal(0,b.Symbols.Count);
        });
        AddTest("cancellation during domain planning cannot leak after state",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),Set(x,2)));var b=Before(p);using var cancel=new CancellationTokenSource();
            try{Plan(p,b,deps:Dependencies(new FixtureDomain{CancelOnPlan=cancel}),token:cancel.Token);throw new Exception("accepted late cancellation");}catch(OperationCanceledException){}Equal(0,b.Symbols.Count);
        });
        AddTest("explicit clock units and monotonic observed tick are mandatory",()=>{
            var p=P(R(null,[],new StageSetTimer(ordinary,1,at)));var b=Before(p);var deps=Dependencies() with {ClockUnits=null};Equal(false,StageRuntimeKernel.Preflight(p,deps).Ready);
            Reject("ClockRegression",()=>Plan(P(),Before(P()) with {ClockTick=5},new StageClockFact(),4));
        });
        AddTest("time overflow and negative adapter duration reject atomically",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,1,at)));var b=Before(p);
            Reject("TimeOverflow",()=>Plan(p,b,now:long.MaxValue));Reject("InvalidDelay",()=>Plan(p,b,deps:Dependencies(units:new FixtureUnits{Negative=true})));Equal(0,b.Timers.Count);
        });
        AddTest("clear must be final and unknown dungeon is rejected",()=>{
            var p=P(R(null,[],new StageClearPhase(at),Set(x,1)));Equal(false,StageRuntimeKernel.Preflight(p,Dependencies()).Ready);
            var q=P();Reject("UnknownDungeon",()=>Plan(q,Before(q),new StageOwnerDungeonState(new(999),StageDungeonState.Open)));
        });
        AddTest("installation guard rejects stale plan or changed dependency identity",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1)));var b=Before(p);var deps=Dependencies();var plan=Plan(p,b,deps:deps);StageRuntimeKernel.EnsureApplicable(plan,b,deps);
            Reject("StalePlan",()=>StageRuntimeKernel.EnsureApplicable(plan,plan.After,deps));Reject("DependenciesChanged",()=>StageRuntimeKernel.EnsureApplicable(plan,b,Dependencies(new FixtureDomain{Identity="different"})));
        });
        AddTest("snapshot cannot keep timers across a changed unit/domain registry",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,10,at)));var first=Plan(p,Before(p));
            Reject("DependenciesChanged",()=>Plan(p,first.After,new StageClockFact(),1,Dependencies(units:new FixtureUnits{Identity="other units"})));
            Reject("DependenciesChanged",()=>Plan(p,first.After,new StageClockFact(),1,Dependencies(new FixtureDomain{Identity="other domain"})));
        });
        AddTest("newline-delimited registry identities cannot collide for a timer snapshot",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,10,at)));var b=Before(p);
            var original=Dependencies(new FixtureDomain{Identity="a\nb"},new FixtureUnits{Identity="c"});
            var rebound=Dependencies(new FixtureDomain{Identity="a"},new FixtureUnits{Identity="b\nc"});
            var first=Plan(p,b,deps:original);Reject("DependenciesChanged",()=>Plan(p,first.After,new StageClockFact(),1,rebound));
        });
        AddTest("newline-delimited registry identities cannot collide for plan applicability",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1)));var b=Before(p);
            var original=Dependencies(new FixtureDomain{Identity="a\nb"},new FixtureUnits{Identity="c"});
            var rebound=Dependencies(new FixtureDomain{Identity="a"},new FixtureUnits{Identity="b\nc"});
            var first=Plan(p,b,deps:original);Reject("DependenciesChanged",()=>StageRuntimeKernel.EnsureApplicable(first,b,rebound));
        });
        AddTest("absent planner is distinct from a planner named none",()=>{
            var p=P();var b=Before(p);var original=Dependencies() with {Domain=null};var first=Plan(p,b,deps:original);
            Reject("DependenciesChanged",()=>Plan(p,first.After,new StageClockFact(),1,Dependencies(new FixtureDomain{Identity="<none>"})));
        });
        AddTest("registry identity rejects malformed UTF16 instead of replacement aliases",()=>{
            var p=P();var dependencies=Dependencies(new FixtureDomain{Identity="bad\uD800"});
            Equal(false,StageRuntimeKernel.Preflight(p,dependencies).Ready);Reject("Preflight",()=>Plan(p,Before(p),deps:dependencies));
        });
        AddTest("timer restart invalidates a queued older generation",()=>{
            var other=new StageTimerKey(StageTimerFamily.Ordinary,500,14);
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,1,at),new StageSetTimer(other,1,at)),
                R(new StageTimerEndedEvent(ordinary,at),[],new StageResetTimer(other,at),new StageSetTimer(other,4,at)),R(new StageTimerEndedEvent(other,at),[],Set(x,1)));
            var first=Plan(p,Before(p));var due=Plan(p,first.After,new StageClockFact(),3);Equal(0,Value(due.After,x));Equal(15L,due.After.Timers[other].DueTick);
            Equal(1,Value(Plan(p,due.After,new StageClockFact(),15).After,x));
        });
        AddTest("request and pending timer bounds reject without partial changes",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1)));var b=Before(p);Reject("RequestLimit",()=>Plan(p,b,limits:new(MaximumRequests:1)));Equal(0,b.Symbols.Count);
            var q=P(R(null,[],new StageSetTimer(ordinary,1,at)));Reject("TimerLimit",()=>Plan(q,Before(q),limits:new(MaximumTimers:0)));
        });
        AddTest("domain failure after earlier action discards all calculated state",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),Set(x,1)));var b=Before(p);
            try{Plan(p,b,deps:Dependencies(new FixtureDomain{FailAt=2}));throw new Exception("accepted failed domain plan");}catch(InvalidOperationException e)when(e.Message=="fixture domain failed"){}Equal(0,b.Symbols.Count);
        });
        AddTest("clear suppresses derived changes after its terminal action",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageClearPhase(at)),R(Changed(flag),[],Set(x,1)));var n=Plan(p,Before(p));Equal(0,Value(n.After,x));Equal(1,n.OrderedRequests.OfType<StagePhaseClearedRequest>().Count());
        });
        AddTest("zero-delay timers wait for explicit clock fact",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageSetTimer(ordinary,0,at)),R(new StageTimerEndedEvent(ordinary,at),[],Set(x,1)));var first=Plan(p,Before(p));Equal(0,Value(first.After,x));Equal(1,Value(Plan(p,first.After,new StageClockFact()).After,x));
        });
        AddTest("proved dungeon occurrence does not invent cleared state",()=>{
            var p=P(R(new StageDungeonEvent(StageDungeonEventKind.Cleared,dungeon,at),[],Set(x,1)));var n=Plan(p,Before(p),new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,dungeon));Equal(1,Value(n.After,x));Equal(StageDungeonState.Open,n.After.Dungeons[dungeon]);
        });
        AddTest("all comparison operations and a map event are typed",()=>{
            var comparisons=new[]{StageComparison.Equal,StageComparison.Less,StageComparison.LessOrEqual,StageComparison.Greater,StageComparison.GreaterOrEqual};
            int[] rhs={0,1,0,-1,0};for(int i=0;i<comparisons.Length;i++)
            {
                var p=P(R(new StageMapEnteredEvent(new(999),at),[new StageSymbolComparison(x,comparisons[i],rhs[i],at)],Set(flag,1)));
                Equal(1,Value(Plan(p,Before(p),new StageOwnerMapEntered(new(999))).After,flag));
            }
        });
        AddTest("kernel assembly has no infrastructure protocol or SQL dependencies",()=>{
            var references=typeof(StageRuntimeKernel).Assembly.GetReferencedAssemblies().Select(x=>x.Name??"").ToArray();
            Equal(false,references.Any(n=>n.Contains("Infrastructure",StringComparison.OrdinalIgnoreCase)||n.Contains("Protocol",StringComparison.OrdinalIgnoreCase)||n.Contains("Sqlite",StringComparison.OrdinalIgnoreCase)));
        });
        foreach(var domainCase in DomainCases())yield return domainCase;
        foreach(var (name,body) in tests)
            yield return(name,()=>{body();return Task.CompletedTask;});
    }
    private sealed class FixtureUnits : IStageRuntimeClockUnits
    {
        public string Identity{get;init;}="synthetic units ordinary=3 raid=11 delayed-state=5";public bool Negative{get;init;}
        // This is the explicit unbound synthetic units fixture, not a production adapter.
        public bool AppliesTo(StageProgram program)=>true;
        public bool SupportsTimer(StageTimerFamily family)=>true;public bool SupportsDeferredState=>true;
        public long TimerDelayTicks(StageTimerKey key,int rawDuration)=>Negative?-1:checked((long)rawDuration*(key.Family==StageTimerFamily.Ordinary?3:11));
        public long DungeonStateDelayTicks(StageDungeonId dungeon,int rawDelay)=>checked((long)rawDelay*5);
    }
    private sealed record FixtureKickPlan(StageDungeonId Dungeon,StageKickPolicy Policy,ImmutableArray<Guid> ActualFixturePartyRuns) : StageRuntimeDomainRequest;
    private sealed class FixtureDomain : IStageRuntimeDomainPlanner
    {
        public string Identity{get;init;}="synthetic storage-only bindings 1..4";public bool EmptyPlan{get;init;}public bool Counts{get;init;}public bool Kicks{get;init;}
        public CancellationTokenSource? CancelOnPlan{get;init;}
        public int FailAt{get;init;}private int calls;
        public bool CoversMechanic(StageMechanic mechanic)=>mechanic==StageMechanic.ScriptSymbolEffects;
        public bool CanPlan(StageAction action)=>action is StageSetSymbol or StageAssignSymbol or StageSubtractSymbol || Kicks&&action is StageKickDungeon;
        public bool SupportsDungeonTypeCounts=>Counts;
        public int DungeonTypeInCount(StageDomainPlanningContext context,string type,CancellationToken token)=>Counts&&type=="arena"?2:throw new InvalidOperationException("unregistered fixture occupancy");
        public ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext context,StageAction action,CancellationToken token)
        {
            if(++calls==FailAt)throw new InvalidOperationException("fixture domain failed");
            CancelOnPlan?.Cancel();if(EmptyPlan)return [];
            if(context.SymbolDelta is {} delta)
            {
                if(delta.Symbol.Key is <1 or >4)throw new InvalidOperationException("fixture has no actual raid symbol bindings");
                return [new StageStorageOnlySymbolRequest(delta.Symbol,delta.Before,delta.After,Identity)];
            }
            if(Kicks&&action is StageKickDungeon kick)return [new FixtureKickPlan(kick.Dungeon,kick.Policy,[Guid.Parse("33333333-3333-3333-3333-333333333333")])];
            throw new InvalidOperationException("fixture action is not implemented");
        }
    }
}
