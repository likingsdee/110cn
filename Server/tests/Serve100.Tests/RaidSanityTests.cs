using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic grammar, source identities, owner scope and UID23/UID7 fixtures.
// These do not certify an actual roster, native VM timing, C1898 authority or readiness.
// ushort.MaxValue is a native empty-slot sentinel; its rejection is a new red
// boundary relative to the frozen original candidate, not covered by its old20/20.
internal static class RaidSanityTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var tests=new List<(string,Action)>();
        var at=new StageSourceSpan("synthetic.etc",1,2,new('A',64));
        StageAction init=new StageOzmaInitSanity(100,at),max=new StageOzmaSetSanityMax(30,at),heal=new StageOzmaSanityRecovery(at),full=new StageOzmaSanityFullRecovery(at),always=new StageOzmaSanityRecoveryAlways(at);
        ImmutableArray<StageRawRow> Raw()
        {
            var rows=ImmutableArray.CreateBuilder<StageRawRow>();rows.Add(new("SANITY GAUGE",[],at));
            foreach(var (tag,values) in new (string,int[])[]{("START",[100]),("START MAX",[100]),("LIMIT EXPAND MAX",[130]),("THRONE OF THE CHAOS ENTER LIMIT",[80]),("RETURN VILLAGE",[10]),("REVIVAL COIN",[50]),("EGO IN CHAOS MAP CLEAR",[50]),("SANITY HEAL BUFF",[5,5,300]),("SANITY HEAL BUFF ALWAYS",[5,5]),("EGO IN CHAOS MAP TIME",[32]),("SPECIAL EGO IN CHAOS MAP TIME",[30]),("EGO IN CHAOS MAP RETURN MERCY TIME",[5000]),("EGO IN VICTIM MONSTER INDEX",[107002246]),("EGO OUT VICTIM MONSTER INDEX",[107002247]),("SPECIAL EGO IN VICTIM MONSTER INDEX",[107002258]),("SANITY HEAL BUFF GUIDE",[5,10,1800]),("SANITY HEAL BUFF ALWAYS GUIDE",[5,10])})
                rows.Add(new(tag,values.Select(v=>(StageRawAtom)new StageRawInteger(v,v.ToString(System.Globalization.CultureInfo.InvariantCulture),2)).ToImmutableArray(),at));
            rows.Add(new("/SANITY GAUGE",[],at));return rows.ToImmutable();
        }
        StageProgram ProgramOf(ImmutableArray<StageRawRow>? raw=null)
        {
            var rule=new StageRule(0,null,[],[init,max,heal,full,always],at);
            var stage=new StageDefinition(0,"fixture",new("fixture.img",0),null,[],[],[],[rule],[0],[],[StageMechanic.OzmaSanity],at);
            return new(7,new("synthetic.etc",new('B',64),new('C',64),"synthetic.etc.symbol",new('D',64),new('E',64)),ImmutableDictionary<string,StageSymbol>.Empty,new(2,[1800,1200],null,300,3,[0,0,0,0],null,12,3,1,[98,2],300,[]),new(null,[],[],raw??Raw(),[],[]),[stage],[StageMechanic.OzmaSanity]);
        }
        var program=ProgramOf();var definition=OzmaSanityDefinition.Freeze(program);var policy=OzmaSanityPolicy.LocalSeconds();
        var scope=new StageExecutionScope(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),7,0,1,StageRuntimeKernel.SourceIdentity(program));
        ImmutableArray<ushort> roster=[23,7];var planner=new OzmaSanityPlanner();
        OzmaSanitySnapshot Fresh()=>OzmaSanityPlanner.Create(definition,scope,roster,0,policy);
        OzmaSanityInput Input(OzmaSanitySnapshot before,long now=0,params StageAction[] actions)=>new(before.Scope,before.Version,Guid.NewGuid(),now,roster,actions.ToImmutableArray());
        OzmaSanityPlan Plan(OzmaSanitySnapshot before,long now=0,params StageAction[] actions)=>planner.Plan(definition,before,Input(before,now,actions),policy);
        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(string code,Action action){try{action();}catch(OzmaSanityException e){Eq(code,e.Code);return;}Check.True(false,"Expected OzmaSanityException: "+code);}
        void Add(string name,Action action)=>tests.Add((name,action));
        Add("Ozma sanity create keeps only supplied synthetic UIDs and raw ordinary values",()=>{var b=Fresh();Eq(2,b.Members.Count);Eq(100,b.Members[23].Current);Eq(100,b.Members[7].Max);Eq(false,b.RecoveryAlways);Eq(130,definition.LimitMax);Eq(300,definition.Fields["SANITY HEAL BUFF"][2]);Eq(19,definition.RawRows.Length);});
        Add("Ozma sanity SetMax is base plus bonus and does not accumulate",()=>{var b=Fresh();var a=Plan(b,0,max).After;Eq(130,a.Members[23].Max);Eq(100,a.Members[23].Current);var c=Plan(a,0,max).After;Eq(130,c.Members[23].Max);Eq(100,c.Members[7].Current);Eq(100,b.Members[23].Max);});
        Add("Ozma sanity FullRecovery fills the supplied synthetic roster at its current maximum",()=>{var a=Plan(Fresh(),0,max,full);Eq(130,a.After.Members[7].Current);Eq("23,7",string.Join(',',a.Changes.Select(c=>c.Member)));});
        Add("Ozma sanity normal recovery uses explicit ticks and excludes expiry",()=>{var p=OzmaSanityPolicy.LocalSeconds(2);var b=OzmaSanityPlanner.Create(definition,scope,roster,0,p);var a=planner.Plan(definition,b,Input(b,0,max,heal),p).After;Eq(600L,a.RecoveryUntilTick);Eq(100,planner.Plan(definition,a,Input(a,9),p).After.Members[23].Current);Eq(105,planner.Plan(definition,a,Input(a,10),p).After.Members[23].Current);});
        Add("Ozma sanity normal window has 59 inclusive scheduled heals before exclusive 300",()=>{var a=Plan(Fresh(),0,max,heal).After;var injured=a with {Members=a.Members.SetItems(a.Members.Select(p=>new KeyValuePair<ushort,OzmaSanityMember>(p.Key,p.Value with {Current=0})))};var p=Plan(injured,300);Eq(130,p.After.Members[23].Current);Eq(null,p.After.RecoveryUntilTick);Eq(null,p.After.NextRecoveryTick);Eq(59L,p.TemporaryPulses);});
        Add("Ozma sanity always recovery is cadence preserving and bounded catchup",()=>{var a=Plan(Fresh(),0,max,always).After;var b=Plan(a,2,always).After;Eq(5L,b.NextAlwaysTick);var c=Plan(b,15);Eq(115,c.After.Members[7].Current);Eq(3L,c.AlwaysPulses);Eq(20L,c.After.NextAlwaysTick);});
        Add("Ozma sanity Init resets baseline and temporary window but keeps always schedule",()=>{var a=Plan(Fresh(),0,max,heal,always,full).After;var b=Plan(a,1,init).After;Eq(100,b.Members[23].Max);Eq(100,b.Members[23].Current);Eq(null,b.RecoveryUntilTick);Eq(true,b.RecoveryAlways);Eq(5L,b.NextAlwaysTick);});
        Add("Ozma sanity clock advance precedes source ordered actions",()=>{var a=Plan(Fresh(),0,max,always).After;var b=Plan(a,5,init,max);Eq(1L,b.AlwaysPulses);Eq(100,b.After.Members[23].Current);Eq(130,b.After.Members[23].Max);});
        Add("Ozma sanity two recovery channels add without exceeding max",()=>{var a=Plan(Fresh(),0,max,always,heal).After;Eq(110,Plan(a,5).After.Members[23].Current);Eq(130,Plan(a,50000).After.Members[23].Current);});
        Add("Ozma sanity recovery refresh replaces window and first due without stacking",()=>{var a=Plan(Fresh(),0,max,heal).After;var b=Plan(a,3,heal).After;Eq(8L,b.NextRecoveryTick);Eq(303L,b.RecoveryUntilTick);Eq(100,Plan(b,5).After.Members[23].Current);});
        Add("Ozma sanity same operation is replay only and changed payload conflicts",()=>{var b=Fresh();var input=Input(b,0,max);var a=planner.Plan(definition,b,input,policy);var replay=planner.Plan(definition,a.After,input,policy);Eq(true,replay.Replay);Eq(a.After,replay.After);Eq(0,replay.Changes.Length);Reject("OperationConflict",()=>planner.Plan(definition,a.After,new(input.Scope,input.ExpectedVersion,input.OperationId,1,roster,input.Actions),policy));});
        Add("Ozma sanity replayed older receipt never rolls state back",()=>{var b=Fresh();var i=Input(b,0,max);var a=planner.Plan(definition,b,i,policy).After;var c=Plan(a,0,full).After;var replay=planner.Plan(definition,c,i,policy);Eq(c,replay.After);Eq(130,replay.After.Members[7].Current);});
        Add("Ozma sanity scope version roster and policy fence inputs",()=>{var b=Fresh();Reject("ScopeMismatch",()=>planner.Plan(definition,b,new(scope with {PhaseGeneration=2},0,Guid.NewGuid(),0,roster,[]),policy));Reject("VersionMismatch",()=>planner.Plan(definition,b,new(scope,8,Guid.NewGuid(),0,roster,[]),policy));Reject("RosterMismatch",()=>planner.Plan(definition,b,new(scope,0,Guid.NewGuid(),0,[23,9],[]),policy));Reject("PolicyMismatch",()=>planner.Plan(definition,b,Input(b),OzmaSanityPolicy.LocalSeconds(2)));});
        Add("Ozma sanity source and unknown action never return partial plans",()=>{var b=Fresh();Reject("SourceMismatch",()=>OzmaSanityPlanner.Create(definition,scope with {SourceIdentity="other"},roster,0,policy));Reject("UnsupportedAction",()=>Plan(b,0,max,new StageClearPhase(at)));Reject("UnsupportedAction",()=>Plan(b,0,new StageOzmaSetSanityMax(31,at)));Eq(100,b.Members[23].Max);});
        Add("Ozma sanity roster is positive unique nonempty and resource bounded",()=>{foreach(var ids in new ImmutableArray<ushort>[]{[],[0],[ushort.MaxValue],[7,7],Enumerable.Range(1,13).Select(v=>(ushort)v).ToImmutableArray()})Reject("InvalidRoster",()=>OzmaSanityPlanner.Create(definition,scope,ids,0,policy));});
        Add("Ozma sanity configuration unknown duplicate missing and invalid numeric fail",()=>{var raw=Raw();foreach(var rows in new[]{raw.Add(raw[1]),raw.RemoveAt(1),raw.SetItem(1,raw[1] with {Tag="UNKNOWN"}),raw.SetItem(3,raw[3] with {Atoms=[new StageRawInteger(256,"256",2)]})})Reject("InvalidConfiguration",()=>OzmaSanityDefinition.Freeze(ProgramOf(rows)));});
        Add("Ozma sanity clock regression capacity and overflow return no partial result",()=>{var b=Plan(Fresh(),1).After;Reject("ClockRegression",()=>Plan(b,0));var p=OzmaSanityPolicy.LocalSeconds(1,1);var s=OzmaSanityPlanner.Create(definition,scope,roster,0,p);var a=planner.Plan(definition,s,Input(s,0,max),p).After;Reject("OperationLimit",()=>planner.Plan(definition,a,Input(a,0,full),p));var unchanged=Fresh();Reject("ArithmeticOverflow",()=>Plan(unchanged,long.MaxValue,max,always));Eq(false,unchanged.RecoveryAlways);Eq(100,unchanged.Members[23].Max);});
        Add("Ozma sanity malformed member state and foreign source action fail",()=>{var b=Fresh();Reject("InvalidSnapshot",()=>Plan(b with {Members=b.Members.SetItem(23,new(100,101))}));Reject("UnsupportedAction",()=>Plan(b,0,new StageOzmaInitSanity(100,at with {ResourcePath="foreign.etc"})));});
        Add("Ozma sanity cancelled plan yields no result or changed before",()=>{var b=Fresh();using var c=new CancellationTokenSource();c.Cancel();Check.Throws<OperationCanceledException>(()=>planner.Plan(definition,b,Input(b,0,max),policy,c.Token));Eq(100,b.Members[23].Max);});
        Add("Ozma sanity Game assembly keeps the sanity Infrastructure Protocol SQL boundary",()=>{var references=typeof(OzmaSanityPlanner).Assembly.GetReferencedAssemblies().Select(a=>a.Name??"").ToArray();Eq(false,references.Any(n=>n.Contains("Infrastructure",StringComparison.OrdinalIgnoreCase)||n.Contains("Protocol",StringComparison.OrdinalIgnoreCase)||n.Contains("Sqlite",StringComparison.OrdinalIgnoreCase)));});

        foreach(var (name,body) in tests)
            yield return(name,()=>{body();return Task.CompletedTask;});
    }
}
