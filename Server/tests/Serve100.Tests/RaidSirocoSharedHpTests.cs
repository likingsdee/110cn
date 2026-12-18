using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic source-shape/run/actor fixture only. Actual-source Freeze9/3/9 is
// separately checked through root's existing actual provider tests; no exports,
// research paths, new provider or text compiler belong in this formal file.
internal static partial class RaidSirocoSharedHpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var (program,forms,formBindings)=Fixture();
var scope=new StageExecutionScope(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),6,1,2,StageRuntimeKernel.SourceIdentity(program));
var policy=SirocoSharedHpPolicy.LocalDelegatedV1(10);string registry=new('9',64);
var allDungeons=program.Stages[1].Dungeons.ToImmutableDictionary(d=>d.Id,d=>d.Id.Value is >=100000269 and <=100000271?StageDungeonState.Open:d.InitialState);
SirocoSharedHpDefinition Definition()=>SirocoSharedHpDefinition.Freeze(program,formBindings);
SirocoSharedHpFrame Frame(SirocoSharedHpSnapshot? b=null)=>new(scope,10,new(100,1000),[23,24,25],
    (b?.Values??ImmutableDictionary<int,int>.Empty).SetItem(221,0).SetItem(222,1).SetItem(223,2),allDungeons);
SirocoSharedHpSnapshot Fresh(SirocoSharedHpDefinition d)=>SirocoSharedHpPlanner.Create(d,Frame(),policy,registry);
StageSymbol Target(StageAction action)=>action switch {StageSetSymbol a=>a.Target,StageSubtractSymbol a=>a.Target,_=>throw new Exception("Unexpected test action")};
SirocoSharedHpInput Script(SirocoSharedHpSnapshot b,StageAction action,int after,SirocoSharedHpFrame? frame=null,Guid? operation=null)
{var f=frame??Frame(b);var symbol=Target(action);return new(scope,b.Version,operation??Guid.NewGuid(),Guid.NewGuid(),registry,f,action,new(symbol,f.Symbols.GetValueOrDefault(symbol.Key),after));}
SirocoSharedHpSnapshot Started(SirocoSharedHpDefinition d)
{var b=Fresh(d);return SirocoSharedHpPlanner.Plan(d,b,Script(b,d.Writes[0].Action,10000),policy).After;}
SirocoSharedHpRun Run(int key)
{int slot=key-227;var form=forms.Single(f=>f.TypeValue==slot);return new(new Guid((byte)(31+slot),0,0,new byte[8]),new Guid((byte)(41+slot),0,0,new byte[8]),1,(ushort)(23+slot),[(ushort)(23+slot)],new(100000269+slot),(ushort)(402+slot),form.MonsterIndex,slot,formBindings.Identity,true);}
SirocoSharedHpInput Report(SirocoSharedHpSnapshot b,int key,uint value,long sequence=1,Guid? operation=null,SirocoSharedHpReport? report=null)
    =>new(scope,b.Version,operation??Guid.NewGuid(),Guid.NewGuid(),registry,Frame(b),report:report??new(0,(uint)key,value,sequence,b.Streams[key].ResetGeneration,Run(key)));
void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
void Reject(string code,Action body){try{body();}catch(SirocoSharedHpException error){Eq(code,error.Code);return;}throw new InvalidOperationException("Expected "+code);}
var tests=new List<(string,Action)>();void Add(string name,Action body)=>tests.Add((name,body));
Add("native controller progress accepts actual nonfirst reporters and stable stream survives membership changes",()=>
{
 var d=Definition();var native=SirocoSharedHpPolicy.SharedNativePreparedControllerMode0V1(10);
 var b=SirocoSharedHpPlanner.Create(d,Frame(),native,registry);b=SirocoSharedHpPlanner.Plan(d,b,Script(b,d.Writes[0].Action,10000),native).After;
 var expected=forms.Single(form=>form.TypeValue==0);var controller=new SirocoSharedHpNativeController(402,109011200,new('A',64),new('B',64),formBindings.ProcSource,expected);
 var run=Run(227) with {ActorKey=0,MonsterIndex=0,Members=[23,24],Reporter=24,NativeController=controller};
 var first=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,100,report:new(0,227,100,1,0,run)),native);
 Eq((ushort)24,first.After.Streams[227].Run!.Reporter);Eq(0,first.After.Streams[227].Run!.MonsterIndex);Eq(109011200U,first.After.Streams[227].Run!.NativeController!.ControllerCode);
 var survivor=run with {Members=[24,25],Reporter=25};var second=SirocoSharedHpPlanner.Plan(d,first.After,Report(first.After,227,200,2,report:new(0,227,200,2,0,survivor)),native);
 Eq(200,second.After.Values[227]);Eq((ushort)25,second.After.Streams[227].Run!.Reporter);
 Reject("InvalidRun",()=>SirocoSharedHpPlanner.Plan(d,second.After,Report(second.After,227,300,3,report:new(0,227,300,3,0,survivor with {Reporter=23})),native));
 Reject("RunStreamChanged",()=>SirocoSharedHpPlanner.Plan(d,second.After,Report(second.After,227,300,3,report:new(0,227,300,3,0,survivor with {NativeController=controller with {ActorKey=403}})),native));
});
Add("native controller policy rejects fictional form actor aliases and legacy policy remains separated",()=>
{
 var d=Definition();var native=SirocoSharedHpPolicy.SharedNativePreparedControllerMode0V1(10);
 var b=SirocoSharedHpPlanner.Create(d,Frame(),native,registry);b=SirocoSharedHpPlanner.Plan(d,b,Script(b,d.Writes[0].Action,10000),native).After;
 var expected=forms.Single(form=>form.TypeValue==0);var witness=new SirocoSharedHpNativeController(402,109011200,new('A',64),new('B',64),formBindings.ProcSource,expected);
 var run=Run(227) with {ActorKey=0,MonsterIndex=0,NativeController=witness};
 foreach(var invalid in new[]{run with {NativeController=null},run with {ActorKey=402,MonsterIndex=expected.MonsterIndex},
   run with {NativeController=witness with {ControllerCode=(uint)expected.MonsterIndex}},run with {NativeController=witness with {LayoutHash="missing"}},
   run with {NativeController=witness with {ExpectedForm=expected with {MonsterIndex=109011200}}}})
   Reject("InvalidRun",()=>SirocoSharedHpPlanner.Plan(d,b,Report(b,227,100,report:new(0,227,100,1,0,invalid)),native));
 var legacy=Started(d);Reject("InvalidRun",()=>SirocoSharedHpPlanner.Plan(d,legacy,Report(legacy,227,100,report:new(0,227,100,1,0,run)),policy));
 Eq(true,Run(227).NativeController is null);Eq(false,policy.NativeController);
});
Add("synthetic ordinary nine writes and only three shared dungeons freeze",()=>
{var d=Definition();Eq(9,d.Writes.Length);Eq(3,d.Bindings.Length);Eq(9,program.Special.SharedHp.Count(b=>!b.IncludedInOrdinaryScope));Eq(3,d.Writes.Count(w=>w.Action is StageSubtractSymbol));Eq(false,d.CanPlan(new StageAssignSymbol(program.Symbols["SIROCO HP"],program.Symbols["TRUECOFFIN1 DAMAGE"],d.Writes[0].Action.Source)));});
Add("missing symbols stay absent and do not qualify an initial report",()=>
{var d=Definition();var b=Fresh(d);Eq(0,b.Values.Count);Eq(3,b.Streams.Count);Reject("AggregateUninitialized",()=>SirocoSharedHpPlanner.Plan(d,b,Report(b,227,1),policy));
 foreach(int value in new[]{-1,10001})Reject("InvalidFrame",()=>SirocoSharedHpPlanner.Create(d,Frame() with {Symbols=Frame().Symbols.Add(227,value)},policy,registry));});
Add("source ordered subtracts retain negative intermediate HP and source SET1",()=>
{
 var d=Definition();var b=Started(d);foreach(var (key,value) in new(int,uint)[]{(227,4000),(228,5000),(229,6000)})b=SirocoSharedHpPlanner.Plan(d,b,Report(b,key,value),policy).After;
 foreach(var (key,value) in new[]{(227,6000),(228,1000),(229,-5000)}){var action=d.Writes.Single(w=>w.Action is StageSubtractSymbol s&&s.SourceSymbol.Key==key).Action;var p=SirocoSharedHpPlanner.Plan(d,b,Script(b,action,value),policy);Eq(value,p.After.Values[226]);Eq(1,p.Effects.Length);Eq(SirocoSharedHpChangeKind.ScriptWrite,p.Effects[0].Kind);Eq(null,p.OwnerFact);b=p.After;}
 var clamp=d.Writes.Single(w=>w.Action is StageSetSymbol {Target.Key:226,Operand:StageConstantOperand {Value:1}}).Action;
 b=SirocoSharedHpPlanner.Plan(d,b,Script(b,clamp,1),policy).After;Eq(1,b.Values[226]);Eq(4000,b.Values[227]);
});
Add("each exact giveup SET0 advances only its own reset generation",()=>
{
 var d=Definition();var b=Started(d);foreach(int key in new[]{227,228,229})b=SirocoSharedHpPlanner.Plan(d,b,Report(b,key,100),policy).After;
 foreach(int key in new[]{227,228,229}){var reset=d.Writes.Single(w=>Target(w.Action).Key==key).Action;b=SirocoSharedHpPlanner.Plan(d,b,Script(b,reset,0),policy).After;Eq(0,b.Values[key]);Eq(1L,b.Streams[key].ResetGeneration);Eq(null,b.Streams[key].Run);}
 Eq(10000,b.Values[226]);
});
Add("source aggregate reset does not invent counter or run reset",()=>
{var d=Definition();var b=Started(d);b=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,300),policy).After;var reset=d.Writes.Last(w=>w.Action is StageSetSymbol {Target.Key:226,Operand:StageConstantOperand {Value:10000}}).Action;var p=SirocoSharedHpPlanner.Plan(d,b,Script(b,reset,10000),policy);Eq(300,p.After.Values[227]);Eq(0L,p.After.Streams[227].ResetGeneration);Eq(b.Streams[227],p.After.Streams[227]);});
Add("delegated report is bounded current offset and never changes aggregate or actor HP",()=>
{
 var d=Definition();var b=Started(d);var p=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,700),policy);Eq(700,p.After.Values[227]);Eq(10000,p.After.Values[226]);Eq(227,p.OwnerFact!.Symbol.Key);Eq(700,p.OwnerFact.Value);Eq(SirocoSharedHpChangeKind.DelegatedOffsetReport,p.Effects.Single().Kind);
 var same=SirocoSharedHpPlanner.Plan(d,p.After,Report(p.After,227,700,2),policy);Eq(null,same.OwnerFact);Eq(1,same.Effects.Length);
 Eq(699,SirocoSharedHpPlanner.Plan(d,p.After,Report(p.After,227,699,2),policy).OwnerFact!.Value);
 foreach(var bad in new[]{new SirocoSharedHpReport(1,227,700,2,0,Run(227)),new(0,228,700,2,0,Run(227)),new(0,227,10001,2,0,Run(227)),new(0,227,uint.MaxValue,2,0,Run(227))})Reject("InvalidReport",()=>SirocoSharedHpPlanner.Plan(d,b,Report(b,227,0,report:bad),policy));
 Reject("ReportSequence",()=>SirocoSharedHpPlanner.Plan(d,p.After,Report(p.After,227,800,1),policy));
});
Add("real owner witness must bind source slot roster form run and actor",()=>
{
 var d=Definition();var b=Started(d);var run=Run(227);
 foreach(var bad in new[]{run with {RunId=Guid.Empty},run with {RunId=scope.RaidId},run with {RunId=run.PartyId},run with {ActorKey=0},run with {ActorKey=ushort.MaxValue},run with {Reporter=24},run with {Members=[99]},run with {Dungeon=new(100000367)},run with {MonsterIndex=109011200},run with {FormBindingsIdentity=new('0',64)},run with {Active=false}})
   Reject("InvalidRun",()=>SirocoSharedHpPlanner.Plan(d,b,Report(b,227,100,report:new(0,227,100,1,0,bad)),policy));
 var p=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,100),policy);var changed=run with {RunId=Guid.NewGuid()};Reject("RunStreamChanged",()=>SirocoSharedHpPlanner.Plan(d,p.After,Report(p.After,227,200,2,report:new(0,227,200,2,0,changed)),policy));
});
Add("scope version evidence current VM clock and stage fences are exact",()=>
{
 var d=Definition();var b=Started(d);var a=d.Writes[0].Action;var i=Script(b,a,10000);
 Reject("ScopeMismatch",()=>SirocoSharedHpPlanner.Plan(d,b,new(scope with {Epoch=2},b.Version,Guid.NewGuid(),Guid.NewGuid(),registry,i.Frame,a,i.Delta),policy));
 Reject("VersionMismatch",()=>SirocoSharedHpPlanner.Plan(d,b,new(scope,b.Version+1,Guid.NewGuid(),Guid.NewGuid(),registry,i.Frame,a,i.Delta),policy));
 Reject("InvalidInput",()=>SirocoSharedHpPlanner.Plan(d,b,new(scope,b.Version,Guid.NewGuid(),Guid.Empty,registry,i.Frame,a,i.Delta),policy));
 Reject("RegistryMismatch",()=>SirocoSharedHpPlanner.Plan(d,b,new(scope,b.Version,Guid.NewGuid(),Guid.NewGuid(),new('0',64),i.Frame,a,i.Delta),policy));
 Reject("VmMismatch",()=>SirocoSharedHpPlanner.Plan(d,b,Script(b,a,10000,i.Frame with {Symbols=i.Frame.Symbols.Remove(226)}),policy));
 Reject("ClockRegression",()=>SirocoSharedHpPlanner.Plan(d,b,Script(b,a,10000,i.Frame with {Moment=new(99,1000)}),policy));
 Reject("StageRegression",()=>SirocoSharedHpPlanner.Plan(d,b,Script(b,a,10000,i.Frame with {StageVersion=9}),policy));
});
Add("exact historical replay returns current snapshot and never repeats a fact",()=>
{
 var d=Definition();var b=Started(d);var i=Report(b,227,500);var p=SirocoSharedHpPlanner.Plan(d,b,i,policy);var reset=d.Writes.Single(w=>Target(w.Action).Key==227).Action;var later=SirocoSharedHpPlanner.Plan(d,p.After,Script(p.After,reset,0),policy).After;
 var replay=SirocoSharedHpPlanner.Plan(d,later,i,policy);Eq(true,replay.Replay);Eq(later,replay.After);Eq(0,replay.Effects.Length);Eq(null,replay.OwnerFact);
 Reject("OperationConflict",()=>SirocoSharedHpPlanner.Plan(d,later,new(scope,i.ExpectedVersion,i.OperationId,i.EvidenceId,registry,i.Frame,report:i.Report! with {CurrentOffset=501}),policy));
 Reject("ResetGeneration",()=>SirocoSharedHpPlanner.Plan(d,later,Report(later,227,600,2,report:new(0,227,600,2,0,Run(227))),policy));
});
Add("source arithmetic delta and declaration identity cannot be forged",()=>
{
 var d=Definition();var b=Started(d);var a=d.Writes[0].Action;
 Reject("InvalidDelta",()=>SirocoSharedHpPlanner.Plan(d,b,Script(b,a,9999),policy));
 var foreign=((StageSetSymbol)a) with {At=a.Source with {ResourcePath="foreign"}};Reject("UnsupportedAction",()=>SirocoSharedHpPlanner.Plan(d,b,Script(b,foreign,10000),policy));
 var invalid=program with {Special=program.Special with {SharedHp=program.Special.SharedHp.RemoveAt(0)}};Reject("InvalidDefinition",()=>SirocoSharedHpDefinition.Freeze(invalid,formBindings));
 var type=program.Symbols["TRUECOFFIN1 TYPE"];
 invalid=program with {Symbols=program.Symbols.Remove(type.Name).Add("foreign type",new(type.Key,"foreign type"))};
 Reject("InvalidDefinition",()=>SirocoSharedHpDefinition.Freeze(invalid,formBindings));
});
Add("checked arithmetic generation and operation cap never return partial changes",()=>
{
 var d=Definition();var b=Started(d);var sub=d.Writes.First(w=>w.Action is StageSubtractSymbol).Action;
 var broken=b with {Values=b.Values.SetItem(226,int.MinValue).SetItem(227,1)};Reject("ArithmeticOverflow",()=>SirocoSharedHpPlanner.Plan(d,broken,Script(broken,sub,0),policy));
 var reset=d.Writes.Single(w=>Target(w.Action).Key==227).Action;broken=b with {Streams=b.Streams.SetItem(227,new(long.MaxValue))};Reject("ArithmeticOverflow",()=>SirocoSharedHpPlanner.Plan(d,broken,Script(broken,reset,0),policy));
 var small=SirocoSharedHpPolicy.LocalDelegatedV1(10,1);var start=SirocoSharedHpPlanner.Create(d,Frame(),small,registry);var p=SirocoSharedHpPlanner.Plan(d,start,Script(start,d.Writes[0].Action,10000),small);
 Reject("OperationLimit",()=>SirocoSharedHpPlanner.Plan(d,p.After,Script(p.After,d.Writes[0].Action,10000),small));Eq(10000,b.Values[226]);
});
Add("cancelled calculation has no partial result",()=>
{var d=Definition();var b=Fresh(d);using var stop=new CancellationTokenSource();stop.Cancel();try{_=SirocoSharedHpPlanner.Plan(d,b,Script(b,d.Writes[0].Action,10000),policy,stop.Token);throw new Exception("cancel accepted");}catch(OperationCanceledException){Check.True(true);}Eq(0,b.Values.Count);});
Add("current H change permits offset regression and zero without source reset",()=>
{
 var d=Definition();var b=Started(d);b=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,700),policy).After;
 var subtract=d.Writes.Single(w=>w.Action is StageSubtractSymbol s&&s.SourceSymbol.Key==227).Action;
 b=SirocoSharedHpPlanner.Plan(d,b,Script(b,subtract,9300),policy).After;
 var lower=SirocoSharedHpPlanner.Plan(d,b,Report(b,227,200,2),policy);Eq(200,lower.After.Values[227]);Eq(200,lower.OwnerFact!.Value);Eq(9300,lower.After.Values[226]);
 var zero=SirocoSharedHpPlanner.Plan(d,lower.After,Report(lower.After,227,0,3),policy);Eq(0,zero.After.Values[227]);Eq(0,zero.OwnerFact!.Value);
 Eq(0L,zero.After.Streams[227].ResetGeneration);Eq(b.Streams[227].Run!.RunId,zero.After.Streams[227].Run!.RunId);Eq(b.Streams[227].Run!.ActorKey,zero.After.Streams[227].Run!.ActorKey);Eq(3L,zero.After.Streams[227].LastSequence);Eq(9300,zero.After.Values[226]);
 var again=SirocoSharedHpPlanner.Plan(d,zero.After,Report(zero.After,227,350,4),policy);Eq(350,again.OwnerFact!.Value);Eq(0L,again.After.Streams[227].ResetGeneration);
});
Add("review party identity cannot alias its owning raid identity",()=>
{
 var d=Definition();var b=Started(d);var aliased=Run(227) with {PartyId=scope.RaidId};
 Reject("InvalidRun",()=>SirocoSharedHpPlanner.Plan(d,b,Report(b,227,100,report:new(0,227,100,1,0,aliased)),policy));
 Eq(10000,b.Values[226]);Eq(false,b.Values.ContainsKey(227));Eq(1,b.Receipts.Count);
});

        return tests.Select(test=>(test.Item1,(Func<Task>)(()=>{test.Item2();return Task.CompletedTask;}))).Concat(ModeCases());
    }
    private static (StageProgram,ImmutableArray<SirocoBossFormSourceBinding>,SirocoBossFormSourceBindings) Fixture()
    {
        string Hash(char c)=>new(c,64);
        const string path="fixture/siroco.etc";
        StageSourceSpan At(int start,int end)=>new(path,start,end,Hash('A'));
        var symbols=new[]{new StageSymbol(221,"TRUECOFFIN1 TYPE"),new(222,"TRUECOFFIN2 TYPE"),new(223,"TRUECOFFIN3 TYPE"),new(224,"ORIGIN TYPE"),new(226,"SIROCO HP"),new(227,"TRUECOFFIN1 DAMAGE"),new(228,"TRUECOFFIN2 DAMAGE"),new(229,"TRUECOFFIN3 DAMAGE")}.ToImmutableDictionary(s=>s.Name);
        StageSymbol Sym(int key)=>symbols.Values.Single(s=>s.Key==key);
        var archive=new StageArchiveIdentity(Hash('A'),12345);
        var slots=Enumerable.Range(0,3).Select(n=>new SirocoBossDungeonSourceBinding(new(100000269+n),Sym(221+n))).ToImmutableArray();
        var forms=new[]{new SirocoBossFormSourceBinding(0,109011149,[2,1],new(archive,"Monster/fixture/Ghili.mob",Hash('C'))),new(1,109011279,[0,1],new(archive,"Monster/fixture/Reste.mob",Hash('D'))),new(2,109011144,[1,1],new(archive,"Monster/fixture/Leveche.mob",Hash('E')))}.ToImmutableArray();
        var proc=new SirocoBossResourceEvidence(archive,"Monster/fixture/Dummy/Proc.act",Hash('B'));
        var dungeons=slots.Select((slot,n)=>new StageDungeonDefinition(slot.Dungeon,"truecoffin",new(Sym(227+n),0),StageDungeonState.Open,1,null,null,null,null,At(1,4000))).ToImmutableArray();
        var shared=slots.Select((slot,n)=>new StageSharedHpBinding(slot.Dungeon,Sym(227+n),true,At(1,4000)))
            .Concat(Enumerable.Range(0,9).Select(n=>new StageSharedHpBinding(new(100000367+n),Sym(227+n%3),false,At(1,4000)))).ToImmutableArray();
        StageSetSymbol Set(int key,int value,int line)=>new(Sym(key),StageSetOperation.AssignConstant,new StageConstantOperand(value),At(line,line+3));
        var rules=ImmutableArray.CreateBuilder<StageRule>();
        rules.Add(new(0,null,[],[new StageSirocoSetBossType(At(2060,2063)),Set(226,10000,2068)],At(2060,2080)));
        rules.Add(new(33,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,1,1),At(2758,2760)),[],[new StageSubtractSymbol(Sym(226),Sym(227),At(2764,2768)),new StageSubtractSymbol(Sym(226),Sym(228),At(2770,2774)),new StageSubtractSymbol(Sym(226),Sym(229),At(2776,2780))],At(2750,2800)));
        rules.Add(new(34,new StageSymbolChangedEvent(Sym(226),At(2810,2812)),[new StageSymbolComparison(Sym(226),StageComparison.LessOrEqual,0,At(2814,2816))],[Set(226,1,2824)],At(2810,2830)));
        rules.Add(new(39,null,[],[Set(226,10000,2938)],At(2930,2950)));
        foreach(var (ordinal,key,line) in new[]{(41,227,3006),(43,228,3064),(45,229,3122)})rules.Add(new(ordinal,new StageDungeonEvent(StageDungeonEventKind.GaveUp,new(100000269+key-227),At(line-5,line-3)),[],[Set(key,0,line)],At(line-6,line+5)));
        rules.Add(new(99,null,[],[new StageSirocoChangeBossType(At(3201,3203))],At(3200,3210)));
        var phase0=new StageDefinition(0,"synthetic0",new("fixture.img",0),null,[],[],[],[],[],[],[],At(1,1000));
        var phase1=new StageDefinition(1,"synthetic1",new("fixture.img",0),null,dungeons,[],[],rules.ToImmutable(),[],[],[],At(1,4000));
        var program=new StageProgram(6,new(path,Hash('B'),Hash('A'),path+".symbol",Hash('D'),Hash('E')){Archive=archive},symbols,new(2,[1,1],null,0,0,[0,0,0,0],null,16,4,1,[1,2],300,[]),new(null,[],shared,[],[],[]),[phase0,phase1],[]);
        return(program,forms,SirocoBossFormSourceBindings.Freeze(program,proc,slots,forms));
    }
}
