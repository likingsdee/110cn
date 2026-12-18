using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic pure-planner tests for explicitly named LOCAL server policies.
// These do not prove native HP-per-second math, owner prepared publication,
// reward persistence, client UI or RuntimeReady. Owner adapter tests must prove
// one initialization effect for201/203/204/205/206/207, ordered script206 through
// SetInvincible, and speed202 from the current StageDomainPlanningContext.
internal static class RaidShipTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var tests=new List<(string Name,Action Run)>();
        var at=new StageSourceSpan("fixture.etc",1,20,new('A',64));
        StageProgram ProgramOf(int max=10000,ImmutableArray<int>? decrease=null,ImmutableArray<int>? armor=null)
        {
            var stages=Enumerable.Range(0,2).Select(i=>new StageDefinition((byte)i,"fixture",new("fixture.img",0),null,[],[],[],[],[],[],[StageMechanic.PreySlenikon],at)).ToImmutableArray();
            return new(3,new("fixture.etc",new('B',64),new('C',64),"fixture.symbol",new('D',64),new('E',64)),
                new[]{new StageSymbol(201,"SLENIKON HP"),new StageSymbol(202,"SLENIKON SPEED"),new StageSymbol(203,"SLENIKON FROM AREA"),new StageSymbol(204,"SLENIKON TO AREA"),new StageSymbol(205,"SLENIKON ARRIVAL TIME"),new StageSymbol(206,"SLENIKON INVINCIBILITY"),new StageSymbol(207,"SLENIKON ARMOR LEVEL")}.ToImmutableDictionary(s=>s.Name),
                new(2,[3600,3600],3600,0,15,[0,0,24,24],2,12,3,1,[59,2],300,[]),
                new(new(max,decrease??[2,17],1300,2000,0,armor??[6000,2000],[],at),[],[],[],[],[]),stages,[StageMechanic.PreySlenikon]);
        }
        PreyShipDefinition Def()=>PreyShipDefinition.Freeze(ProgramOf());
        StageExecutionScope Scope(PreyShipDefinition d,byte stage=0)=>new(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),3,stage,stage+1,d.SourceIdentity);
        PreyShipPolicy Policy(long frequency=10,long maxGap=3600)=>PreyShipPolicy.LocalPerSecondRingV1(frequency,maxGap);
        PreyShipSnapshot Fresh(PreyShipDefinition d,PreyShipPolicy p,byte stage=0,bool invincible=false,int? retain=null)
            =>PreyShipPlanner.Initialize(d,Scope(d,stage),new(100,1000),p,new(invincible,retain.HasValue?PreyShipHpSeed.RetainSupplied:PreyShipHpSeed.Maximum,retain)).After;
        PreyShipPlan Run(PreyShipDefinition d,PreyShipSnapshot b,PreyShipPolicy p,long tick,long unix,PreyShipCommand? c=null,int? speed=null)
            =>PreyShipPlanner.Plan(d,b,new(b.Scope,b.Version,new(tick,unix),c??new PreyShipClock(),speed.HasValue?ImmutableDictionary<int,int>.Empty.Add(202,speed.Value):null),p);
        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(string code,Action run){try{run();}catch(PreyShipException e){Eq(code,e.Code);return;}throw new Exception("expected rejection "+code);}
        void Add(string name,Action run)=>tests.Add((name,run));

        Add("initialize immutable max HP and exact typed symbol seed",()=>{var d=Def();var p=Policy();var plan=PreyShipPlanner.Initialize(d,Scope(d),new(100,1000),p,new(false,PreyShipHpSeed.Maximum));Eq(StageRuntimeKernel.SourceIdentity(ProgramOf()),d.SourceIdentity);Eq(10000,plan.After.Hp);Eq(0L,plan.After.Version);Eq(0,plan.After.FromArea);Eq(301,plan.After.ToArea);Eq(1000L,plan.After.ArrivalUnixSeconds);Eq("201,203,204,205,206,207",string.Join(',',plan.Deltas.Select(x=>x.Key)));Eq("201:10000,203:0,204:301,205:1000,206:0,207:0",string.Join(',',plan.Deltas.Select(x=>$"{x.Key}:{x.After}")));Check.True(plan.Deltas.All(x=>x.Before is null));Eq(false,plan.RuntimeReady);Eq(null,plan.Failure);});
        Add("integer remainder crosses subsecond and second boundaries",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);var a=Run(d,b,p,103,1000).After;Eq(10000,a.Hp);Eq(6L,a.DamageRemainder);var c=Run(d,a,p,106,1000).After;Eq(9999,c.Hp);Eq(2L,c.DamageRemainder);var e=Run(d,c,p,110,1001).After;Eq(9998,e.Hp);Eq(0L,e.DamageRemainder);Eq(10000,b.Hp);});
        Add("phase wire index chooses explicit local raw per second rate",()=>{var d=Def();var p=Policy();var b=Fresh(d,p,1,false,5000);var a=Run(d,b,p,110,1001).After;Eq(4983,a.Hp);Eq((byte)1,a.StageIndex);});
        Add("phase2 max retention and invincibility are explicit inputs",()=>{var d=Def();var p=Policy();Eq(10000,Fresh(d,p,1).Hp);var b=Fresh(d,p,1,true,4321);Eq(4321,b.Hp);Eq(true,b.Invincible);Reject("InvalidInitialization",()=>Fresh(d,p,0,false,123));});
        Add("invincible time clears old remainder and never accrues debt",()=>{var d=Def();var p=Policy();var a=Run(d,Fresh(d,p),p,103,1000).After;var protectionPlan=Run(d,a,p,103,1000,new PreyShipSetInvincible(true));var protect=protectionPlan.After;Check.True(protectionPlan.Deltas.Any(x=>x.Key==206&&x.Before==0&&x.After==1));Eq(0L,protect.DamageRemainder);var safe=Run(d,protect,p,2103,1200).After;Eq(10000,safe.Hp);Eq(0L,safe.DamageRemainder);var exposed=Run(d,safe,p,2103,1200,new PreyShipSetInvincible(false)).After;var hurt=Run(d,exposed,p,2108,1200).After;Eq(9999,hurt.Hp);});
        Add("protection change integrates preceding vulnerable time first",()=>{var d=Def();var p=Policy();var a=Run(d,Fresh(d,p),p,110,1001,new PreyShipSetInvincible(true));Eq(9998,a.After.Hp);Eq(true,a.After.Invincible);Eq(0L,a.After.DamageRemainder);});
        Add("duplicate clock is immutable no version delta or failure",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);var a=Run(d,b,p,100,1000);Eq(b,a.After);Eq(true,a.DuplicateClock);Eq(0,a.Deltas.Length);Eq(null,a.Failure);});
        Add("clock pair rewind mismatch and bounded catchup reject atomically",()=>{var d=Def();var p=Policy(10,3);var b=Fresh(d,p);Reject("ClockRegression",()=>Run(d,b,p,99,1000));Reject("ClockRegression",()=>Run(d,b,p,101,999));Reject("ClockPairMismatch",()=>Run(d,b,p,100,1001));Reject("ClockGapExceeded",()=>Run(d,b,p,131,1003));Eq(10000,b.Hp);});
        Add("zero HP emits typed fail exactly once without reward effects",()=>{var d=Def();var p=Policy();var b=Fresh(d,p,1,false,1);var a=Run(d,b,p,101,1000);Eq(0,a.After.Hp);Eq(0L,a.After.DamageRemainder);Eq(PreyShipFailureReason.HpDepleted,a.Failure!.Reason);var c=Run(d,a.After,p,102,1000);Eq(null,c.Failure);Eq(false,c.RuntimeReady);});
        Add("ring SLENIKON reads actual positive symbol202 and writes203204205",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);var a=Run(d,b,p,100,1000,new PreyShipSlenikon(),15);Eq(301,a.After.FromArea);Eq(302,a.After.ToArea);Eq(1015L,a.After.ArrivalUnixSeconds);Eq("203,204,205",string.Join(',',a.Deltas.Select(x=>x.Key)));Reject("MissingSpeed",()=>Run(d,b,p,100,1000,new PreyShipSlenikon()));foreach(int speed in new[]{0,-1})Reject("InvalidSpeed",()=>Run(d,b,p,100,1000,new PreyShipSlenikon(),speed));var stage2=Fresh(d,p,1);Eq(1007L,Run(d,stage2,p,100,1000,new PreyShipSlenikon(),7).After.ArrivalUnixSeconds);});
        Add("ring wraps316 to301 and refuses early second movement",()=>{var d=Def();var p=Policy();var b=Fresh(d,p) with {FromArea=315,ToArea=316};var a=Run(d,b,p,100,1000,new PreyShipSlenikon(),10);Eq(316,a.After.FromArea);Eq(301,a.After.ToArea);Reject("MoveBeforeArrival",()=>Run(d,a.After,p,101,1000,new PreyShipSlenikon(),10));var c=Run(d,a.After,p,200,1010,new PreyShipSlenikon(),10);Eq(301,c.After.FromArea);Eq(302,c.After.ToArea);Eq(1020L,c.After.ArrivalUnixSeconds);});
        Add("clock death precedes move and never produces motion",()=>{var d=Def();var p=Policy();var b=Fresh(d,p,1,false,1);var a=Run(d,b,p,101,1000,new PreyShipSlenikon(),15);Eq(0,a.After.Hp);Eq(301,a.After.ToArea);Eq(false,a.Deltas.Any(x=>x.Key is 203 or 204 or 205));Eq(PreyShipFailureReason.HpDepleted,a.Failure!.Reason);});
        Add("local armor boundaries are0above6000 1above2000 else2",()=>{var d=Def();var p=Policy();foreach(var (hp,armor) in new[]{(6001,0),(6000,1),(2001,1),(2000,2),(0,2)}){var b=Fresh(d,p,1,false,hp);Eq(armor,b.ArmorRaw);}var c=Run(d,Fresh(d,p,1,false,6001),p,101,1000);Eq(1,c.After.ArmorRaw);Eq(true,c.Deltas.Any(x=>x.Key==207&&x.After==1));});
        Add("scope old generation version and changed program source fence",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);Reject("ScopeMismatch",()=>PreyShipPlanner.Plan(d,b,new(b.Scope with {PhaseGeneration=2},0,new(100,1000),new PreyShipClock()),p));Reject("VersionMismatch",()=>PreyShipPlanner.Plan(d,b,new(b.Scope,1,new(100,1000),new PreyShipClock()),p));var other=PreyShipDefinition.Freeze(ProgramOf() with {Source=ProgramOf().Source with {RuleTextUtf8Sha256=new('F',64)}});Reject("SourceMismatch",()=>Run(other,b,p,100,1000));});
        Add("configuration and frequency policy cannot rebind existing state",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);var changed=PreyShipDefinition.Freeze(ProgramOf(decrease:[3,17]));Reject("DefinitionMismatch",()=>Run(changed,b,p,100,1000));Reject("PolicyMismatch",()=>Run(d,b,Policy(20),100,1000));Reject("PolicyMismatch",()=>Run(d,b,p with {MaximumElapsedTicks=1},100,1000));});
        Add("configuration rejects missing negative arity boundary and wrong reserved symbol",()=>{foreach(var program in new[]{ProgramOf(max:0),ProgramOf(decrease:[2]),ProgramOf(decrease:[2,-1]),ProgramOf(armor:[5000,2000]),ProgramOf() with {Special=ProgramOf().Special with {PreyShip=null}},ProgramOf() with {Symbols=ProgramOf().Symbols.SetItem("SLENIKON SPEED",new(999,"SLENIKON SPEED"))}})Reject("InvalidConfiguration",()=>PreyShipDefinition.Freeze(program));});
        Add("snapshot malformed remainder coordinates HP and identity reject",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);foreach(var malformed in new[]{b with {DamageRemainder=10},b with {Hp=-1},b with {ToArea=317},b with {FromArea=1},b with {ArmorRaw=2},b with {LastMonotonicTick=-1}})Reject("InvalidSnapshot",()=>Run(d,malformed,p,100,1000));Reject("SourceMismatch",()=>Run(d,b with {Scope=b.Scope with {SourceIdentity="foreign"}},p,100,1000));});
        Add("checked version and Unix deadline overflow return no partial state",()=>{var d=Def();var p=Policy();var b=Fresh(d,p);Reject("ArithmeticOverflow",()=>Run(d,b with {Version=long.MaxValue},p,101,1000));var near=PreyShipPlanner.Initialize(d,Scope(d),new(100,int.MaxValue-2),p,new(false,PreyShipHpSeed.Maximum)).After;Reject("ArithmeticOverflow",()=>Run(d,near,p,100,int.MaxValue-2,new PreyShipSlenikon(),3));Eq(301,near.ToArea);});
        Add("frequency limits bad owner clocks and cancellation reject",()=>{foreach(long f in new[]{0L,-1L,1_000_000_001L})Reject("InvalidPolicy",()=>Policy(f));Reject("InvalidPolicy",()=>Policy(10,0));var d=Def();var p=Policy();var b=Fresh(d,p);Reject("InvalidClock",()=>Run(d,b,p,101,(long)int.MaxValue+1));using var source=new CancellationTokenSource();source.Cancel();try{PreyShipPlanner.Plan(d,b,new(b.Scope,0,new(100,1000),new PreyShipClock()),p,source.Token);throw new Exception("accepted cancellation");}catch(OperationCanceledException){}Eq(10000,b.Hp);});
        Add("large frequency exact integration avoids floating point and per-tick loops",()=>{var d=Def();var p=Policy(1_000_000_000);var b=Fresh(d,p,1,false,10000);var a=Run(d,b,p,100+3_000_000_000L,1003);Eq(9949,a.After.Hp);Eq(0L,a.After.DamageRemainder);});

        foreach(var (name,run) in tests)
            yield return(name,()=>{run();return Task.CompletedTask;});
    }
}
