using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidVmSymbolTests
{
    internal static StageSourceSpan At(int line=10,string path="vm-fixture.etc")=>new(path,line,line+1,new('A',64));
    internal static StageProgram Program(byte raid=6,int key=201,string name="FLOOR",StageSetOperation operation=StageSetOperation.AssignConstant,int value=1,bool hp=false)
    {
        var target=new StageSymbol(key,name);var operand=new StageSymbol(888,"operand");var at=At();
        var action=new StageSetSymbol(target,operation,new StageConstantOperand(value),at);
        var rows=hp?ImmutableArray.Create(new StageDungeonDefinition(new(100000596),null,new(target,1),StageDungeonState.Open,1,null,null,null,null,At(30))):ImmutableArray<StageDungeonDefinition>.Empty;
        var first=new StageDefinition(0,"phase0",new("fixture.img",0),null,rows,[],[],[new(0,null,[],[action],new("vm-fixture.etc",5,999,new('B',64)))],[0],[],[],new("vm-fixture.etc",1,1000,new('C',64)));
        var second=new StageDefinition(1,"phase1",new("fixture.img",0),null,[],[],[],[],[],[],[],new("vm-fixture.etc",1001,2000,new('D',64)));
        return new(raid,new("vm-fixture.etc",new('E',64),new('F',64),"vm-fixture.etc.symbol",new('1',64),new('2',64)){Archive=new(new('3',64),1000)},new[]{target,operand}.ToImmutableDictionary(s=>s.Name),
            new(2,[3600,3600],3600,0,0,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),[first,second],[]);
    }
    internal static StageSetSymbol Action(StageProgram p,byte phase=0)=>(StageSetSymbol)p.Stages[phase].Rules[0].OrderedActions[0];
    internal static StageProgram WithAction(StageProgram p,StageSetSymbol action)
        =>p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=p.Stages[0].Rules.SetItem(0,p.Stages[0].Rules[0] with {OrderedActions=[action]})})};
    internal static StageExecutionState Before(StageProgram p,byte phase=0)
    {
        var scope=new StageExecutionScope(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),p.RaidType,phase,1,StageRuntimeKernel.SourceIdentity(p));
        return StageRuntimeKernel.Create(p,scope) with {Version=7,ClockTick=5};
    }
    internal static StageDomainPlanningContext Context(StageExecutionState b,StageSetSymbol action,int before,int after)
        =>new(b.Scope,b.Version,6,ImmutableDictionary<int,int>.Empty.Add(action.Target.Key,before).Add(888,3),b.Dungeons,new(action.Target,before,after));
    internal static readonly string DomainIdentity=new('9',64);
    private static void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
    private static void Invalid(Action action)=>Check.Throws<StageRuntimeException>(()=>{try{action();}catch(StageRuntimeException e){Eq("InvalidDomainPlan",e.Code);throw;}});
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var (name,body) in SyntheticCases())yield return("Raid VM storage: "+name,()=>{body();return Task.CompletedTask;});
    }
    private static IEnumerable<(string,Action)> SyntheticCases()
    {
        yield return("real raid registry folds storage and binds its exact child identity",()=>
        {
            var p=Program();var b=Before(p) with {Version=0,ClockTick=0};var evidence=Guid.NewGuid();
            var before=new LocalRaidMechanicsSnapshot(b.Scope,[23]);
            var planner=new LocalRaidMechanicsPlanner(p,b,before,evidence,1,1000);
            var dependencies=new StageRuntimeDependencies(planner,null,[]);
            Eq(true,StageRuntimeKernel.Preflight(p,dependencies).Ready);
            var plan=new StageRuntimeKernel().Plan(p,b,new(b.Scope,0,1,evidence,new StageActivationFact()),dependencies);
            Eq(1,plan.After.Symbols[201]);var storage=plan.OrderedRequests.OfType<StageStorageOnlySymbolRequest>().ToArray();
            Eq(2,storage.Length);Eq("0,1",string.Join(',',storage.Select(r=>r.Before)));Eq(true,storage.All(r=>r.After==1));
            Eq(before,planner.Materialize(plan,dependencies));
            var changed=WithAction(p,new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(2),At()));
            Eq(StageRuntimeKernel.SourceIdentity(p),StageRuntimeKernel.SourceIdentity(changed));
            var other=new LocalRaidMechanicsPlanner(changed,b,before,evidence,1,1000);
            Eq(false,planner.Identity==other.Identity);
            Check.Throws<StageRuntimeException>(()=>StageRuntimeKernel.EnsureApplicable(plan,b,dependencies with {Domain=other}));
        });
        yield return("joint raid coverage refuses a remaining dedicated write beside an approved counter",()=>
        {
            var p=Program();var known=Action(p);var dedicated=new StageSymbol(226,"SIROCO HP");
            p=p with {Symbols=p.Symbols.Add(dedicated.Name,dedicated),Stages=p.Stages.SetItem(0,p.Stages[0] with
                {Rules=p.Stages[0].Rules.SetItem(0,p.Stages[0].Rules[0] with {OrderedActions=[known,new StageSetSymbol(dedicated,StageSetOperation.AssignConstant,new StageConstantOperand(1),At())]})})};
            var b=Before(p);var planner=new LocalRaidMechanicsPlanner(p,b,new(b.Scope,[23]),Guid.NewGuid(),1,1000);
            Eq(true,planner.CanPlan(known));Eq(false,planner.CoversMechanic(StageMechanic.ScriptSymbolEffects));
            Eq(false,StageRuntimeKernel.Preflight(p,new(planner,null,[])).Ready);
        });
        yield return("declared lifecycle storage returns the exact value-bearing request",()=>{var p=Program(3,107,"1PHASE INIT");var v=LocalRaidVmSymbolBindings.Freeze(p);var a=Action(p);var b=Before(p);var req=v.Plan(b,Context(b,a,0,1),a,DomainIdentity);Eq(a.Target,req.Symbol);Eq(0,req.Before);Eq(1,req.After);Eq(DomainIdentity,req.BindingIdentity);Eq(true,v.CanPlan(a));Eq("LifecycleLatch",v.Entries.Single().SourceKind);Eq(0,b.Symbols.Count);});
        yield return("checked source ADD and SUB match current prefix operands",()=>{foreach(var (operation,expected) in new[]{(StageSetOperation.Add,7),(StageSetOperation.Subtract,3)}){var p=Program(operation:operation,value:2);var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);var a=Action(p);Eq(expected,v.Plan(b,Context(b,a,5,expected),a,DomainIdentity).After);}});
        yield return("equal before and after still produces explicit storage classification",()=>{var p=Program(value:1);var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);var req=v.Plan(b,Context(b,Action(p),1,1),Action(p),DomainIdentity);Eq(1,req.Before);Eq(1,req.After);});
        yield return("raid key and name are all exact without normalization",()=>{foreach(var p in new[]{Program(3,201,"FLOOR"),Program(6,201,"floor"),Program(6,201,"FLOOR "),Program(7,201,"FLOOR")}){var v=LocalRaidVmSymbolBindings.Freeze(p);Eq(false,v.CanPlan(Action(p)));Eq(0,v.Entries.Length);}});
        yield return("other dedicated targets and ASSIGN SUB classes stay blocked",()=>{foreach(var (raid,key,name) in new(byte,int,string)[]{(3,206,"SLENIKON INVINCIBILITY"),(6,226,"SIROCO HP"),(6,103,"KICK OUT CHARACTER"),(7,305,"SANITY MAX"),(7,235,"THRONECHAOS2 DAMAGE")}){var p=Program(raid,key,name);var v=LocalRaidVmSymbolBindings.Freeze(p);Eq(false,v.CanPlan(Action(p)));}var q=Program();var classifier=LocalRaidVmSymbolBindings.Freeze(q);Eq(false,classifier.CanPlan(new StageAssignSymbol(Action(q).Target,new(888,"operand"),At())));Eq(false,classifier.CanPlan(new StageSubtractSymbol(Action(q).Target,new(888,"operand"),At())));});
        yield return("a new foreign or changed source action is never a frozen declaration",()=>{var p=Program();var v=LocalRaidVmSymbolBindings.Freeze(p);var a=new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(1),At(path:"foreign.etc"));Eq(false,v.CanPlan(a));Invalid(()=>v.Plan(Before(p),Context(Before(p),a,0,1),a,DomainIdentity));});
        yield return("coverage is declared across phases while Plan requires the current phase",()=>{var p=Program();var later=new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(2),At(1010));p=p with {Stages=p.Stages.SetItem(1,p.Stages[1] with {Rules=[new(0,null,[],[later],new("vm-fixture.etc",1005,1999,new('B',64)))]})};var v=LocalRaidVmSymbolBindings.Freeze(p);Eq(true,v.CanPlan(later));Eq(false,v.CanStore(1,new(105,"1PHASE SUCCESS")));Invalid(()=>v.Plan(Before(p),Context(Before(p),later,0,2),later,DomainIdentity));var b=Before(p,1);Eq(2,v.Plan(b,Context(b,later,0,2),later,DomainIdentity).After);});
        yield return("missing unrelated stale or fabricated SymbolDelta refuses",()=>{var p=Program();var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);var a=Action(p);var c=Context(b,a,0,1);foreach(var bad in new[]{c with {SymbolDelta=null},c with {SymbolDelta=new(new(888,"operand"),0,1)},c with {SymbolDelta=new(a.Target,7,1)},c with {SymbolDelta=new(a.Target,0,2)}})Invalid(()=>v.Plan(b,bad,a,DomainIdentity));});
        yield return("overflow returns no request and leaves inputs unchanged",()=>{foreach(var (op,before) in new[]{(StageSetOperation.Add,int.MaxValue),(StageSetOperation.Subtract,int.MinValue)}){var p=Program(operation:op);var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);var c=Context(b,Action(p),before,0);Invalid(()=>v.Plan(b,c,Action(p),DomainIdentity));Eq(before,c.Symbols[201]);Eq(0,b.Symbols.Count);}});
        yield return("owner source epoch version and monotonic prefix are exact",()=>{var p=Program();var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);var a=Action(p);var c=Context(b,a,0,1);foreach(var bad in new[]{c with {Scope=c.Scope with {Owner=Guid.NewGuid()}},c with {Scope=c.Scope with {SourceIdentity=new('0',64)}},c with {Scope=c.Scope with {Epoch=2}},c with {InputVersion=6},c with {ClockTick=4}})Invalid(()=>v.Plan(b,bad,a,DomainIdentity));});
        yield return("symbol operand is canonical and evaluated from the exact current prefix",()=>{var p=Program(operation:StageSetOperation.Add);var a=new StageSetSymbol(Action(p).Target,StageSetOperation.Add,new StageSymbolOperand(new(888,"operand")),At());p=WithAction(p,a);var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);Eq(8,v.Plan(b,Context(b,a,5,8),a,DomainIdentity).After);Invalid(()=>v.Plan(b,Context(b,a,5,9),a,DomainIdentity));});
        yield return("script HP needs an actual current-phase HP INFO witness",()=>{var p=Program(7,51,"100000596 DGN HP",hp:true);var v=LocalRaidVmSymbolBindings.Freeze(p);Eq("ScriptHpProgress",v.Entries.Single().SourceKind);Eq(100000596,v.Entries.Single().HpSources.Single().Dungeon.Value);var b=Before(p);Eq(typeof(StageStorageOnlySymbolRequest),v.Plan(b,Context(b,Action(p),0,1),Action(p),DomainIdentity).GetType());Check.Throws<InvalidDataException>(()=>LocalRaidVmSymbolBindings.Freeze(p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Dungeons=[]})}));});
        yield return("identity binds typed operands source spans and HP witnesses beyond opaque source",()=>{var p=Program();var a=LocalRaidVmSymbolBindings.Freeze(p);var changed=WithAction(p,new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(2),At()));Eq(StageRuntimeKernel.SourceIdentity(p),StageRuntimeKernel.SourceIdentity(changed));Eq(false,a.Identity==LocalRaidVmSymbolBindings.Freeze(changed).Identity);var span=At() with {NormalizedLfUtf8Sha256=new('B',64)};changed=WithAction(p,new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(1),span));Eq(false,a.Identity==LocalRaidVmSymbolBindings.Freeze(changed).Identity);var hp=Program(7,51,"100000596 DGN HP",hp:true);var original=LocalRaidVmSymbolBindings.Freeze(hp);var dungeon=hp.Stages[0].Dungeons[0];hp=hp with {Stages=hp.Stages.SetItem(0,hp.Stages[0] with {Dungeons=[dungeon with {HpBinding=dungeon.HpBinding! with {InitialValueRaw=2}}]})};Eq(false,original.Identity==LocalRaidVmSymbolBindings.Freeze(hp).Identity);});
        yield return("strict UTF8 rejects malformed symbol metadata",()=>{var p=Program();var bad=new StageSymbol(999,"bad\uD800");p=p with {Symbols=p.Symbols.Add(bad.Name,bad)};Check.Throws<InvalidDataException>(()=>LocalRaidVmSymbolBindings.Freeze(p));});
        yield return("complete archive and in-rule action source spans are required",()=>{var p=Program();Check.Throws<InvalidDataException>(()=>LocalRaidVmSymbolBindings.Freeze(p with {Source=p.Source with {Archive=null}}));foreach(var span in new[]{At(path:"foreign.etc"),At(1001),At() with {NormalizedLfUtf8Sha256="bad"}}){var changed=WithAction(p,new StageSetSymbol(Action(p).Target,StageSetOperation.AssignConstant,new StageConstantOperand(1),span));Check.Throws<InvalidDataException>(()=>LocalRaidVmSymbolBindings.Freeze(changed));}});
        yield return("unknown targets produce a frozen empty classifier rather than plain fallback",()=>{var p=Program(7,211,"AREA1 HARDMODE CLEAR");var v=LocalRaidVmSymbolBindings.Freeze(p);Eq(0,v.Entries.Length);Eq(false,v.CanPlan(Action(p)));Eq(false,v.CanStore(0,Action(p).Target));Eq(64,v.Identity.Length);});
        yield return("domain registry identity is explicit and validated",()=>{var p=Program();var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);foreach(var id in new[]{"", "bad",new string('x',64)})Invalid(()=>v.Plan(b,Context(b,Action(p),0,1),Action(p),id));});
        yield return("cancelled classification has no request or side effect",()=>{var p=Program();var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);using var stop=new CancellationTokenSource();stop.Cancel();Check.Throws<OperationCanceledException>(()=>v.Plan(b,Context(b,Action(p),0,1),Action(p),DomainIdentity,stop.Token));Eq(0,b.Symbols.Count);});
        yield return("negative counter results remain exact script math rather than clamped policy",()=>{var p=Program(operation:StageSetOperation.Subtract);var v=LocalRaidVmSymbolBindings.Freeze(p);var b=Before(p);Eq(-1,v.Plan(b,Context(b,Action(p),0,-1),Action(p),DomainIdentity).After);});
        yield return("real Kernel applies a classified source write and emits value and change requests",()=>{var p=Program(3,107,"1PHASE INIT");var rule=p.Stages[0].Rules[0];p=p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=[rule with {AllPredicates=[new StageSymbolComparison(Action(p).Target,StageComparison.Equal,0,At())]}]})};var b=Before(p) with {Version=0,ClockTick=0};var classifier=LocalRaidVmSymbolBindings.Freeze(p);var domain=new FixtureDomain(p,b,classifier);var deps=new StageRuntimeDependencies(domain,null,[StageMechanic.AuthoritativeSymbolInputs]);var plan=new StageRuntimeKernel().Plan(p,b,new(b.Scope,0,1,Guid.NewGuid(),new StageActivationFact()),deps);Eq(1,plan.After.Symbols[107]);Eq(1,plan.OrderedRequests.OfType<StageStorageOnlySymbolRequest>().Count());Eq(1,plan.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());Eq(0,b.Symbols.Count);});
    }
    private sealed class FixtureDomain(StageProgram p,StageExecutionState before,LocalRaidVmSymbolBindings bindings) : IStageRuntimeDomainPlanner
    {
        public string Identity {get;}=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("synthetic-only/"+bindings.Identity)));
        public bool CoversMechanic(StageMechanic mechanic)=>mechanic==StageMechanic.ScriptSymbolEffects&&p.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.OrderedActions).All(bindings.CanPlan);
        public bool CanPlan(StageAction action)=>bindings.CanPlan(action);
        public bool SupportsDungeonTypeCounts=>false;
        public int DungeonTypeInCount(StageDomainPlanningContext c,string type,CancellationToken token)=>throw new NotSupportedException();
        public ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext c,StageAction action,CancellationToken token)=>[bindings.Plan(before,c,action,Identity,token)];
    }
}
