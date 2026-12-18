using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidInitializationRuntimeTests
{
    private sealed record Fixture(StageProgram Program,LocalRaidInitialization Prepared,
        LocalRaidMechanicsPlanner Planner,StageRuntimeDependencies Dependencies)
    {
        public StageExecutionPlan Plan(StageOwnerFact? fact=null,StageExecutionState? before=null,
            StageRuntimeDependencies? dependencies=null,Guid? evidence=null,long? clock=null,StageRuntimeLimits? limits=null,CancellationToken token=default)
        {
            var initial=before??Prepared.Before;
            return new StageRuntimeKernel().Plan(Program,initial,new(initial.Scope,initial.Version,clock??Prepared.Image.ClockTick,
                evidence??Prepared.Image.EvidenceId,fact??Prepared.Activation(Planner)),dependencies??Dependencies,limits,token);
        }
    }
    private static Fixture Create()
    {
        StageSymbol first=new(50,"fixture first HP"),second=new(51,"fixture second HP"),later=new(52,"fixture later HP");
        var at=new StageSourceSpan("synthetic/initialization.etc",1,100,new('C',64));
        StageDungeonDefinition D(int id,StageSymbol hp,int value)=>new(new(id),null,new(hp,value),StageDungeonState.Open,1,null,null,null,null,at);
        var rule=new StageRule(0,null,[new StageSymbolComparison(first,StageComparison.Equal,1,at)],
            [new StageSetDungeonState(new(101),StageDungeonState.Closed,at)],at);
        var changed=new StageRule(1,new StageSymbolChangedEvent(first,at),[],[new StageSetDungeonState(new(102),StageDungeonState.Hidden,at)],at);
        var phase=new StageDefinition(0,"SYNTHETIC INIT",new("fixture.img",0),null,[D(101,first,1),D(102,second,9999)],[],[],[rule,changed],[0],[],[],at);
        var program=new StageProgram(6,new(at.ResourcePath,new('A',64),new('B',64),"synthetic/initialization.symbol",new('D',64),new('E',64))
            {Archive=new(new('F',64),1000)},new[]{first,second,later}.ToImmutableDictionary(s=>s.Name),
            new(2,[2400,2400],null,300,3,[0,0,0,0],null,16,8,1,[83,2],300,[]),new(null,[],[],[],[],[]),
            [phase,phase with {WireIndex=1,Dungeons=[D(201,later,1)],Rules=[],PurePredicateRuleOrdinals=[]}],[]);
        var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),6,0,1,StageRuntimeKernel.SourceIdentity(program));
        var prepared=LocalRaidInitialization.Prepare(program,scope,[23],Guid.NewGuid(),100,
            new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.Zero),10,123);
        var planner=new LocalRaidMechanicsPlanner(program,prepared.Before,prepared.Mechanics,prepared.Image.EvidenceId,10,prepared.Image.ActivatedAtUtc.ToUnixTimeSeconds());
        return new(program,prepared,planner,new(planner,LocalRaidClockUnits.LocalSeconds(program,10),[StageMechanic.AuthoritativeSymbolInputs]));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid initialization seeds complete source values before rules without initial change events",()=>
        {
            var f=Create();var p=f.Plan();
            Check.Equal(1,p.After.Symbols[50]);Check.Equal(9999,p.After.Symbols[51]);
            Check.Equal(StageDungeonState.Closed,p.After.Dungeons[new(101)]);
            Check.Equal(StageDungeonState.Open,p.After.Dungeons[new(102)]);
            Check.True(!p.OrderedRequests.OfType<StageSymbolChangedRequest>().Any());
            var seeded=(StageInitializedRequest)p.OrderedRequests[0];
            Check.Equal(f.Prepared.Image.Identity,seeded.Initialization.Identity);Check.Equal(f.Planner.Identity,seeded.DomainIdentity);
            Check.Equal(1L,p.After.Version);Check.True(f.Prepared.Before.Symbols.IsEmpty);
            Check.Equal(StageDungeonState.Open,f.Prepared.Before.Dungeons[new(101)]);
            Check.Equal(f.Prepared.Mechanics,f.Planner.Materialize(p,f.Dependencies));
            return Task.CompletedTask;
        });
        yield return("Raid initialization rejects changed evidence clock baseline or bound planner before publication",()=>
        {
            var f=Create();var activation=f.Prepared.Activation(f.Planner);
            Check.Throws<StageRuntimeException>(()=>f.Plan(activation,evidence:Guid.NewGuid()));
            Check.Throws<StageRuntimeException>(()=>f.Plan(activation,clock:101));
            Check.Throws<StageRuntimeException>(()=>f.Plan(activation,before:f.Prepared.Before with {Symbols=ImmutableDictionary<int,int>.Empty.Add(50,1)}));
            var other=new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before,f.Prepared.Mechanics,f.Prepared.Image.EvidenceId,10,f.Prepared.Image.ActivatedAtUtc.ToUnixTimeSeconds());
            Check.Throws<StageRuntimeException>(()=>f.Plan(activation,dependencies:f.Dependencies with {Domain=other}));
            Check.True(f.Prepared.Before.Symbols.IsEmpty);
            return Task.CompletedTask;
        });
        yield return("Raid initialization cannot be rebound to another roster baseline time or frequency",()=>
        {
            var f=Create();long utc=f.Prepared.Image.ActivatedAtUtc.ToUnixTimeSeconds();
            foreach(var other in new[]{
                new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before,f.Prepared.Mechanics with {Members=[24]},f.Prepared.Image.EvidenceId,10,utc),
                new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before with {Version=1},f.Prepared.Mechanics,f.Prepared.Image.EvidenceId,10,utc),
                new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before,f.Prepared.Mechanics,Guid.NewGuid(),10,utc),
                new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before,f.Prepared.Mechanics,f.Prepared.Image.EvidenceId,11,utc),
                new LocalRaidMechanicsPlanner(f.Program,f.Prepared.Before,f.Prepared.Mechanics,f.Prepared.Image.EvidenceId,10,utc+1)})
                Check.Throws<StageRuntimeException>(()=>f.Prepared.Activation(other));
            return Task.CompletedTask;
        });
        yield return("Raid initialization is initial-only and capacity or cancellation leaves original baseline intact",()=>
        {
            var f=Create();var seed=f.Prepared.Activation(f.Planner);var p=f.Plan(seed);
            Check.Throws<StageRuntimeException>(()=>f.Plan(seed,before:p.After,clock:p.After.ClockTick));
            Check.Throws<StageRuntimeException>(()=>f.Plan(seed,limits:new(MaximumRequests:1)));
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            Check.Throws<OperationCanceledException>(()=>f.Plan(seed,token:cancel.Token));
            Check.True(f.Prepared.Before.Symbols.IsEmpty&&f.Prepared.Before.Timers.IsEmpty);
            Check.Equal(StageDungeonState.Open,f.Prepared.Before.Dungeons[new(101)]);
            return Task.CompletedTask;
        });
        yield return("Raid initialization materialization cannot replace the image mechanics with another same-identity snapshot",()=>
        {
            var basic=Create();var at=basic.Program.Stages[0].Source;
            var symbols=basic.Program.Symbols;
            foreach(var (key,name) in new (int,string)[]{(201,"SLENIKON HP"),(202,"SLENIKON SPEED"),(203,"SLENIKON FROM AREA"),
                (204,"SLENIKON TO AREA"),(205,"SLENIKON ARRIVAL TIME"),(206,"SLENIKON INVINCIBILITY"),(207,"SLENIKON ARMOR LEVEL")})
                symbols=symbols.Add(name,new(key,name));
            var program=basic.Program with {RaidType=3,Symbols=symbols,
                Special=basic.Program.Special with {PreyShip=new(10000,[2,17],1000,1000,1000,[6000,2000],[],at)},
                Stages=basic.Program.Stages.Select(phase=>phase with {Rules=[],PurePredicateRuleOrdinals=[]}).ToImmutableArray()};
            var utc=basic.Prepared.Image.ActivatedAtUtc;
            var scope=basic.Prepared.Image.Scope with {RaidType=3,SourceIdentity=StageRuntimeKernel.SourceIdentity(program)};
            var prepared=LocalRaidInitialization.Prepare(program,scope,[23],Guid.NewGuid(),100,utc,10,123);
            var planner=new LocalRaidMechanicsPlanner(program,prepared.Before,prepared.Mechanics,prepared.Image.EvidenceId,10,utc.ToUnixTimeSeconds());
            var dependencies=new StageRuntimeDependencies(planner,null,[]);
            var plan=new StageRuntimeKernel().Plan(program,prepared.Before,new(scope,0,100,prepared.Image.EvidenceId,prepared.Activation(planner)),dependencies);
            var different=prepared.Mechanics with {Ship=prepared.Mechanics.Ship! with {Hp=9999}};
            var other=new LocalRaidMechanicsPlanner(program,prepared.Before,different,prepared.Image.EvidenceId,10,utc.ToUnixTimeSeconds());
            Check.Equal(planner.Identity,other.Identity);Check.Equal(10000,prepared.Image.Mechanics.Ship!.Hp);
            Check.Throws<StageRuntimeException>(()=>other.Materialize(plan,dependencies with {Domain=other}));
            var initial=(StageInitializedRequest)plan.OrderedRequests[0];
            Check.Throws<StageRuntimeException>(()=>planner.Materialize(plan with {OrderedRequests=plan.OrderedRequests.SetItem(0,initial with {DomainIdentity=new('A',64)})},dependencies));
            return Task.CompletedTask;
        });
        yield return("Raid legacy parameterless activation preserves unseeded generic kernel semantics",()=>
        {
            var f=Create();var p=f.Plan(new StageActivationFact());
            Check.True(p.After.Symbols.IsEmpty);Check.True(!p.OrderedRequests.OfType<StageInitializedRequest>().Any());
            Check.Equal(StageDungeonState.Open,p.After.Dungeons[new(101)]);
            return Task.CompletedTask;
        });
    }
}
