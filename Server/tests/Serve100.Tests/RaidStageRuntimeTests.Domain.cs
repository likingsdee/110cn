using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class RaidStageRuntimeTests
{
    // Synthetic calculated effects isolate causal VM behavior. They are not
    // production HP, spawn, occupancy or actor-authority implementations.
    private static IEnumerable<(string,Func<Task>)> DomainCases()
    {
        var at=new StageSourceSpan("domain-fixture.etc",1,1,new string('C',64));
        StageSymbol flag=new(1,"flag"),x=new(2,"x"),y=new(3,"y");StageDungeonId dungeon=new(101);
        StageSetSymbol Set(StageSymbol symbol,int value)=>new(symbol,StageSetOperation.AssignConstant,new StageConstantOperand(value),at);
        StageSymbolComparison Eq(StageSymbol symbol,int value)=>new(symbol,StageComparison.Equal,value,at);
        StageRule R(StageEvent? e,StagePredicate[] p,params StageAction[] a)=>new(0,e,p.ToImmutableArray(),a.ToImmutableArray(),at);
        StageProgram P(params StageRule[] source)
        {
            var rules=source.Select((r,i)=>r with {Ordinal=i}).ToImmutableArray();
            var stage=new StageDefinition(0,"Synthetic domain",new("fixture.img",0),null,
                [new(dungeon,"arena",new(x,10000),StageDungeonState.Open,1,null,null,null,null,at)],[],[],rules,
                rules.Where(r=>r.EventFilter is null).Select(r=>r.Ordinal).ToImmutableArray(),[],[],at);
            return new(3,new("domain-fixture.etc",new string('A',64),new string('B',64),"domain-fixture.etc.symbol",new string('D',64),new string('E',64)),
                new[]{flag,x,y}.ToImmutableDictionary(s=>s.Name),new(2,[100,100],null,0,0,[0,0,0,0],null,12,null,1,[1,2],300,[]),
                new(null,[],[],[],[],[]),[stage],[]);
        }
        StageExecutionState Before(StageProgram p)=>StageRuntimeKernel.Create(p,new(Guid.NewGuid(),1,Guid.NewGuid(),3,0,1,StageRuntimeKernel.SourceIdentity(p)));
        StageExecutionPlan Plan(StageProgram p,StageExecutionState b,FlowDomain domain,StageOwnerFact? fact=null,StageRuntimeLimits? limits=null)
            =>new StageRuntimeKernel().Plan(p,b,new(b.Scope,b.Version,0,Guid.NewGuid(),fact??new StageActivationFact()),
                new(domain,null,[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]),limits);
        void Reject(string code,Action body)
        {try{body();}catch(StageRuntimeException error){Check.Equal(code,error.Code);return;}throw new Exception("Expected domain rejection "+code);}
        var tests=new List<(string,Action)>();
        tests.Add(("calculated domain dungeon state joins VM and its derived event",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)),
                R(new StageDungeonEvent(StageDungeonEventKind.StateChanged,dungeon,at),[],Set(y,7)));
            var b=Before(p);var domain=new FlowDomain{Effects=(_,_)=>[new StageDomainDungeonStateValueRequest(dungeon,StageDungeonState.Open,StageDungeonState.Closed,FlowDomain.Id)]};
            var plan=Plan(p,b,domain);Check.Equal(StageDungeonState.Closed,plan.After.Dungeons[dungeon]);
            Check.Equal(7,plan.After.Symbols[y.Key]);Check.Equal(StageDungeonState.Open,b.Dungeons[dungeon]);
            var calculated=plan.OrderedRequests.OfType<StageDomainDungeonStateValueRequest>().Single();
            var changed=plan.OrderedRequests.OfType<StageDungeonStateChangedRequest>().Single();
            Check.True(plan.OrderedRequests.IndexOf(calculated)<plan.OrderedRequests.IndexOf(changed));
        }));
        tests.Add(("calculated dungeon states refuse foreign binding stale before unknown identity and invalid state",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)));var b=Before(p);
            var valid=new StageDomainDungeonStateValueRequest(dungeon,StageDungeonState.Open,StageDungeonState.Closed,FlowDomain.Id);
            foreach(var wrong in new[]{valid with {BindingIdentity="another registry"},valid with {Before=StageDungeonState.Closed},valid with {After=(StageDungeonState)9}})
                Reject("InvalidDomainPlan",()=>Plan(p,b,new(){Effects=(_,_)=>[wrong]}));
            Reject("UnknownDungeon",()=>Plan(p,b,new(){Effects=(_,_)=>[valid with {Dungeon=new(999)}]}));
            Reject("InvalidDomainPlan",()=>Plan(p,b,new(){Effects=(_,_)=>[valid,valid with {After=StageDungeonState.Hidden}]}));
            Check.Equal(StageDungeonState.Open,b.Dungeons[dungeon]);Check.Equal(0,b.Symbols.Count);
        }));
        tests.Add(("calculated domain symbol joins VM and derived events",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)),R(new StageSymbolChangedEvent(x,at),[],Set(y,7)));
            var domain=new FlowDomain{Effects=(_,_)=>[new StageDomainSymbolValueRequest(x,0,5,FlowDomain.Id)]};
            var b=Before(p);var plan=Plan(p,b,domain);
            Check.Equal(5,plan.After.Symbols.GetValueOrDefault(x.Key));Check.Equal(7,plan.After.Symbols.GetValueOrDefault(y.Key));
            Check.Equal(1,plan.OrderedRequests.OfType<StageDomainSymbolValueRequest>().Count());Check.Equal(0,b.Symbols.Count);
        }));
        tests.Add(("ordered domain mutations feed following script operands",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at),new StageAssignSymbol(y,x,at)));
            var domain=new FlowDomain{Effects=(_,_)=>[new StageDomainSymbolValueRequest(x,0,1,FlowDomain.Id),new StageDomainSymbolValueRequest(x,1,2,FlowDomain.Id)]};
            var plan=Plan(p,Before(p),domain);Check.Equal(2,plan.After.Symbols[x.Key]);Check.Equal(2,plan.After.Symbols[y.Key]);
        }));
        tests.Add(("stale calculated before rejects the whole immutable plan",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)));var b=Before(p);
            var domain=new FlowDomain{Effects=(_,_)=>[new StageDomainSymbolValueRequest(x,0,1,FlowDomain.Id),new StageDomainSymbolValueRequest(x,0,2,FlowDomain.Id)]};
            Reject("InvalidDomainPlan",()=>Plan(p,b,domain));Check.Equal(0,b.Symbols.Count);
        }));
        tests.Add(("calculated values require canonical symbols and exact registry binding",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)));var b=Before(p);
            Reject("UnknownSymbol",()=>Plan(p,b,new(){Effects=(_,_)=>[new StageDomainSymbolValueRequest(new(x.Key,"alias"),0,1,FlowDomain.Id)]}));
            Reject("InvalidDomainPlan",()=>Plan(p,b,new(){Effects=(_,_)=>[new StageDomainSymbolValueRequest(x,0,1,"other registry")]}));
            Reject("InvalidDomainPlan",()=>Plan(p,b,new(){OverrideDelta=true,Effects=(c,_)=>[new StageDomainSymbolValueRequest(c.SymbolDelta!.Symbol,0,9,FlowDomain.Id)]}));
            Check.Equal(0,b.Symbols.Count);
        }));
        tests.Add(("occupancy observes earlier kicks through an immutable request prefix",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StageKickDungeon(dungeon,StageKickPolicy.Normal,at)),
                R(null,[Eq(flag,1),Eq(y,0),new StageDungeonTypeInCountEquals("arena",0,at)],Set(y,9)));
            StageDomainPlanningContext? first=null;StageDomainPlanningContext? count=null;
            var domain=new FlowDomain{Effects=(c,_)=>{first=c;return [new FlowKick(dungeon)];},
                Count=c=>{count=c;return c.PlannedDomainRequests.OfType<FlowKick>().Any()?0:1;}};
            var plan=Plan(p,Before(p),domain);Check.Equal(9,plan.After.Symbols.GetValueOrDefault(y.Key));
            Check.Equal(1,first!.PlannedDomainRequests.Count);Check.Equal(0,first.PlannedDomainRequests.OfType<FlowKick>().Count());
            Check.Equal(1,count!.PlannedDomainRequests.OfType<FlowKick>().Count());
        }));
        tests.Add(("domain request prefixes belong only to the current calculation",()=>{
            var p=P(R(new StageSymbolChangedEvent(x,at),[],new StageKickDungeon(dungeon,StageKickPolicy.Normal,at)));
            var observed=new List<int>();var domain=new FlowDomain{Effects=(c,_)=>{observed.Add(c.PlannedDomainRequests.Count);return [new FlowKick(dungeon)];}};
            var first=Plan(p,Before(p),domain,new StageOwnerSymbolValue(x,1));
            _=Plan(p,first.After,domain,new StageOwnerSymbolValue(x,2));Check.Equal("0,0",string.Join(',',observed));
        }));
        tests.Add(("domain calculated changes share the same finite request budget",()=>{
            var p=P(R(null,[Eq(flag,0)],Set(flag,1),new StagePreySlenikon(at)));var b=Before(p);
            var domain=new FlowDomain{Effects=(_,_)=>[new StageDomainSymbolValueRequest(x,0,1,FlowDomain.Id)]};
            Reject("RequestLimit",()=>Plan(p,b,domain,limits:new(MaximumRequests:3)));Check.Equal(0,b.Symbols.Count);
        }));
        foreach(var (name,body) in tests)yield return(name,()=>{body();return Task.CompletedTask;});
    }
    private sealed record FlowKick(StageDungeonId Dungeon) : StageRuntimeDomainRequest;
    private sealed class FlowDomain : IStageRuntimeDomainPlanner
    {
        internal const string Id="synthetic causal domain";
        public string Identity=>Id;
        public required Func<StageDomainPlanningContext,StageAction,ImmutableArray<StageRuntimeDomainRequest>> Effects {get;init;}
        public Func<StageDomainPlanningContext,int>? Count {get;init;}
        public bool OverrideDelta {get;init;}
        public bool CoversMechanic(StageMechanic mechanic)=>mechanic is StageMechanic.ScriptSymbolEffects or StageMechanic.PreySlenikon;
        public bool CanPlan(StageAction action)=>action is StageSetSymbol or StageAssignSymbol or StageSubtractSymbol or StagePreySlenikon or StageKickDungeon;
        public bool SupportsDungeonTypeCounts=>Count is not null;
        public int DungeonTypeInCount(StageDomainPlanningContext context,string type,CancellationToken token)=>type=="arena"&&Count is {} count?count(context):throw new InvalidOperationException("Unknown fixture count");
        public ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext context,StageAction action,CancellationToken token)
            =>context.SymbolDelta is {} delta&&!OverrideDelta?[new StageStorageOnlySymbolRequest(delta.Symbol,delta.Before,delta.After,Identity)]:Effects(context,action);
    }
}
