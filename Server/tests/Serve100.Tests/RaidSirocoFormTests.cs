using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Adapted from frozen21-case synthetic harness. Resource/owner integration is
// separate; these fixtures do not authorize actors, occupancy or clear effects.
internal static class RaidSirocoFormTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var cases=new List<(string Name,Action Body)>();
        void Equal<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(string code,Action body){try{body();}catch(SirocoBossFormException e){Equal(code,e.Code);return;}throw new Exception("Expected rejection "+code);}
        string Hash(char c)=>new(c,64);
        var at=new StageSourceSpan("fixture/siroco.etc",100,101,Hash('A'));
        var set=new StageSirocoSetBossType(at);var change=new StageSirocoChangeBossType(at);
        var archive=new StageArchiveIdentity(Hash('A'),12345);
        var symbols=new[]{new StageSymbol(221,"TRUECOFFIN1 TYPE"),new(222,"TRUECOFFIN2 TYPE"),new(223,"TRUECOFFIN3 TYPE"),new(224,"ORIGIN TYPE"),new(227,"TRUECOFFIN1 DAMAGE"),new(228,"TRUECOFFIN2 DAMAGE"),new(229,"TRUECOFFIN3 DAMAGE")}.ToImmutableDictionary(s=>s.Name);
        var slots=Enumerable.Range(0,3).Select(i=>new SirocoBossDungeonSourceBinding(new(100000269+i),symbols[$"TRUECOFFIN{i+1} TYPE"])).ToImmutableArray();
        var forms=new[]{new SirocoBossFormSourceBinding(0,109011149,[2,1],new(archive,"Monster/fixture/Ghili.mob",Hash('C'))),
            new(1,109011279,[0,1],new(archive,"Monster/fixture/Reste.mob",Hash('D'))),
            new(2,109011144,[1,1],new(archive,"Monster/fixture/Leveche.mob",Hash('E')))}.ToImmutableArray();
        var proc=new SirocoBossResourceEvidence(archive,"Monster/fixture/Dummy/Proc.act",Hash('B'));
        var dungeons=slots.Select((s,i)=>new StageDungeonDefinition(s.Dungeon,"truecoffin",new(symbols[$"TRUECOFFIN{i+1} DAMAGE"],0),StageDungeonState.Open,1,null,null,null,null,at)).ToImmutableArray();
        StageDefinition Stage(byte index)=>new(index,"Synthetic stage",new("fixture.img",0),null,index==1?dungeons:[],[],[],index==1?[new(0,null,[],[set,change],at)]:[],[],[],[],at);
        var program=new StageProgram(6,new(at.ResourcePath,Hash('B'),Hash('A'),at.ResourcePath+".symbol",Hash('D'),Hash('E')){Archive=archive},symbols,
            new(2,[1,1],null,0,0,[0,0,0,0],null,16,4,1,[1,2],300,[]),
            new(null,[],slots.Select((s,i)=>new StageSharedHpBinding(s.Dungeon,symbols[$"TRUECOFFIN{i+1} DAMAGE"],true,at)).ToImmutableArray(),[],[],[]),[Stage(0),Stage(1)],[]);
        var policy=SirocoBossFormPolicy.LocalPermutationAndRotateV1();
        SirocoBossFormSourceBindings Bind(StageProgram? p=null,SirocoBossResourceEvidence? pro=null,ImmutableArray<SirocoBossDungeonSourceBinding>? sl=null,ImmutableArray<SirocoBossFormSourceBinding>? f=null)
            =>SirocoBossFormSourceBindings.Freeze(p??program,pro??proc,sl??slots,f??forms);
        var bindings=Bind();var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),6,1,1,StageRuntimeKernel.SourceIdentity(program));
        SirocoBossFormSnapshot Before(SirocoBossFormPolicy? p=null)=>SirocoBossFormPlanner.Create(bindings,scope,123456789,p??policy);
        SirocoBossFormInput Input(SirocoBossFormSnapshot b,StageAction action,Guid? operation=null,long? version=null,ulong? seed=null,StageExecutionScope? inputScope=null)
            =>new(inputScope??b.Scope,version??b.Version,operation??Guid.NewGuid(),seed??b.OwnerSeed,action);
        SirocoBossFormPlan Plan(SirocoBossFormSnapshot b,StageAction action,SirocoBossFormPolicy? p=null)=>new SirocoBossFormPlanner().Plan(bindings,b,Input(b,action),p??policy);
        string Types(SirocoBossFormSnapshot b)=>string.Join(',',slots.Select(s=>b.SymbolValues[s.TypeSymbol.Key]));
        cases.Add(("SET produces a real bound permutation and existing origin",()=>{
            var b=Before();var p=Plan(b,set);Equal(3,p.Assignments.Length);
            Equal("0,1,2",string.Join(',',p.Assignments.Select(a=>a.TypeValue).Order()));Equal(4,p.Changes.Length);
            Equal(true,p.Assignments.Any(a=>a.TypeValue==p.After.SymbolValues[224]));Equal(1L,p.After.Version);
            Equal(true,p.After.PrngCounter>0);Equal(0,b.SymbolValues.Count);Equal(false,p.RuntimeReady);
        }));
        cases.Add(("assignments preserve the externally supplied real monster and raw pair",()=>{
            var p=Plan(Before(),set);foreach(var a in p.Assignments){var source=forms.Single(f=>f.TypeValue==a.TypeValue);
                Equal(source.MonsterIndex,a.MonsterIndex);Equal(string.Join(',',source.PhaseShiftRaw),string.Join(',',a.PhaseShiftRaw));Equal(source.MonsterSource,a.MonsterSource);Equal(proc,a.ProcSource);}
        }));
        cases.Add(("same before and seed give identical SET outputs",()=>{
            var b=Before();var x=Plan(b,set);var y=Plan(b,set);Equal(Types(x.After),Types(y.After));Equal(x.After.SymbolValues[224],y.After.SymbolValues[224]);Equal(x.After.PrngCounter,y.After.PrngCounter);
        }));
        cases.Add(("CHANGE right-rotates real slots and retains origin and PRNG state",()=>{
            var first=Plan(Before(),set).After;var p=Plan(first,change);var values=slots.Select(s=>first.SymbolValues[s.TypeSymbol.Key]).ToArray();
            Equal($"{values[2]},{values[0]},{values[1]}",Types(p.After));Equal(first.SymbolValues[224],p.After.SymbolValues[224]);Equal(first.PrngCounter,p.After.PrngCounter);Equal(3,p.Assignments.Length);
        }));
        cases.Add(("three CHANGE operations restore the same permutation",()=>{
            var first=Plan(Before(),set).After;var x=first;for(int i=0;i<3;i++)x=Plan(x,change).After;Equal(Types(first),Types(x));Equal(4L,x.Version);
        }));
        cases.Add(("matching old operation replay emits no second materialization",()=>{
            var b=Before();var input=Input(b,set);var planner=new SirocoBossFormPlanner();var first=planner.Plan(bindings,b,input,policy);
            var later=Plan(first.After,change).After;var replay=planner.Plan(bindings,later,input,policy);Equal(true,replay.Replay);Equal(later,replay.After);Equal(0,replay.Changes.Length);Equal(0,replay.Assignments.Length);
        }));
        cases.Add(("changed operation payload conflicts",()=>{
            var b=Before();var input=Input(b,set);var p=new SirocoBossFormPlanner().Plan(bindings,b,input,policy);
            Reject("OperationConflict",()=>new SirocoBossFormPlanner().Plan(bindings,p.After,Input(b,change,input.OperationId),policy));
        }));
        cases.Add(("stale version and changed frozen seed reject",()=>{
            var b=Plan(Before(),set).After;Reject("VersionMismatch",()=>new SirocoBossFormPlanner().Plan(bindings,b,Input(b,change,version:0),policy));
            Reject("SeedMismatch",()=>new SirocoBossFormPlanner().Plan(bindings,b,Input(b,set,seed:1),policy));
        }));
        cases.Add(("old scope and source identities reject",()=>{
            var b=Before();Reject("ScopeMismatch",()=>new SirocoBossFormPlanner().Plan(bindings,b,Input(b,set,inputScope:scope with {PhaseGeneration=2}),policy));
            Reject("SourceMismatch",()=>SirocoBossFormPlanner.Create(bindings,scope with {SourceIdentity=Hash('F')},1,policy));
        }));
        cases.Add(("CHANGE before SET is unsupported state",()=>Reject("UninitializedForms",()=>Plan(Before(),change))));
        cases.Add(("unknown or incomplete or duplicate types reject without changing before",()=>{
            var b=Plan(Before(),set).After;foreach(var values in new[]{b.SymbolValues.SetItem(221,9),b.SymbolValues.Remove(223),b.SymbolValues.SetItem(222,b.SymbolValues[221]),b.SymbolValues.SetItem(224,9)})
                Reject("InvalidSnapshot",()=>Plan(b with {SymbolValues=values},change));Equal(4,b.SymbolValues.Count);
        }));
        cases.Add(("exact frozen action source is required",()=>{
            var b=Before();Reject("UnsupportedAction",()=>Plan(b,new StageSirocoSetBossType(at with {StartLine=99})));
        }));
        cases.Add(("different Proc entry binding rejects existing snapshot",()=>{
            var b=Before();var other=Bind(pro:proc with {EntrySha256=Hash('F')});Reject("BindingsMismatch",()=>new SirocoBossFormPlanner().Plan(other,b,Input(b,set),policy));
        }));
        cases.Add(("cross-archive Proc or monster evidence rejects",()=>{
            var other=archive with {Sha256=Hash('F')};Reject("InvalidSourceBinding",()=>Bind(pro:proc with {Archive=other}));
            Reject("InvalidSourceBinding",()=>Bind(f:forms.SetItem(0,forms[0] with {MonsterSource=forms[0].MonsterSource with {Archive=other}})));
        }));
        cases.Add(("missing real slot, alias symbol or missing mob rejects",()=>{
            Reject("InvalidSourceBinding",()=>Bind(sl:slots.RemoveAt(0)));Reject("InvalidSourceBinding",()=>Bind(sl:slots.SetItem(0,slots[0] with {TypeSymbol=new(221,"alias")})));
            Reject("InvalidSourceBinding",()=>Bind(f:forms.RemoveAt(0)));Reject("InvalidSourceBinding",()=>Bind(sl:slots.SetItem(0,slots[0] with {Dungeon=new(999)})));
        }));
        cases.Add(("unknown form type, empty hash or truncated phase raw rejects",()=>{
            Reject("InvalidSourceBinding",()=>Bind(f:forms.SetItem(0,forms[0] with {TypeValue=3})));
            Reject("InvalidSourceBinding",()=>Bind(pro:proc with {EntrySha256=""}));Reject("InvalidSourceBinding",()=>Bind(f:forms.SetItem(0,forms[0] with {PhaseShiftRaw=[2]})));
        }));
        cases.Add(("operation receipts are finite without history eviction",()=>{
            var limited=SirocoBossFormPolicy.LocalPermutationAndRotateV1(1);var b=Before(limited);var input=Input(b,set);var planner=new SirocoBossFormPlanner();var p=planner.Plan(bindings,b,input,limited);
            Reject("OperationLimit",()=>Plan(p.After,change,limited));Equal(true,planner.Plan(bindings,p.After,input,limited).Replay);Equal(1,p.After.Receipts.Count);
        }));
        cases.Add(("counter exhaustion fails with no partial snapshot",()=>{
            var b=Before() with {PrngCounter=ulong.MaxValue};Reject("ArithmeticOverflow",()=>Plan(b,set));Equal(ulong.MaxValue,b.PrngCounter);Equal(0,b.SymbolValues.Count);
        }));
        cases.Add(("cancelled plan returns no calculation",()=>{
            var b=Before();using var c=new CancellationTokenSource();c.Cancel();Check.Throws<OperationCanceledException>(()=>new SirocoBossFormPlanner().Plan(bindings,b,Input(b,set),policy,c.Token));Equal(0,b.Receipts.Count);
        }));
        cases.Add(("foreign raid, absent archive and altered policy reject",()=>{
            Reject("InvalidSourceBinding",()=>Bind(p:program with {RaidType=7}));Reject("InvalidSourceBinding",()=>Bind(p:program with {Source=program.Source with {Archive=null}}));
            Reject("PolicyMismatch",()=>new SirocoBossFormPlanner().Plan(bindings,Before(),Input(Before(),set),SirocoBossFormPolicy.LocalPermutationAndRotateV1(1)));
        }));
        cases.Add(("missing typed dungeon or shared binding gives a domain rejection",()=>{
            Reject("InvalidSourceBinding",()=>Bind(p:program with {Special=program.Special with {SharedHp=default}}));
            Reject("InvalidSourceBinding",()=>Bind(p:program with {Stages=program.Stages.SetItem(1,program.Stages[1] with {Dungeons=default})}));
        }));
        cases.Add(("Guide binds one actual coffin and cycles three source forms under its named local policy",()=>{
            var slot=new SirocoBossDungeonSourceBinding(new(100000411),symbols["TRUECOFFIN1 TYPE"]);
            var guide=program with {Mode=LocalRaidMode.Guide,
                Special=program.Special with {SharedHp=[new(slot.Dungeon,symbols["TRUECOFFIN1 DAMAGE"],true,at)]},
                Stages=program.Stages.SetItem(1,program.Stages[1] with {Dungeons=[dungeons[0] with {Id=slot.Dungeon}]})};
            var frozen=Bind(p:guide,sl:[slot]);
            var local=SirocoBossFormPolicy.ForMode(LocalRaidMode.Guide);
            Equal(true,local.Identity.StartsWith("LocalSingleFormCycleV1/",StringComparison.Ordinal));
            var guideScope=scope with {SourceIdentity=StageRuntimeKernel.SourceIdentity(guide)};
            var before=SirocoBossFormPlanner.Create(frozen,guideScope,123456789,local);
            var planner=new SirocoBossFormPlanner();var command=Input(before,set);
            var first=planner.Plan(frozen,before,command,local);
            Equal(1,first.Assignments.Length);Equal(100000411,first.Assignments[0].Dungeon.Value);
            Equal(2,first.After.SymbolValues.Count);Equal(first.After.SymbolValues[221],first.After.SymbolValues[224]);
            var current=first.After;var seen=new HashSet<int>();
            for(int i=0;i<3;i++){
                seen.Add(current.SymbolValues[221]);var next=planner.Plan(frozen,current,Input(current,change),local);
                Equal(current.PrngCounter,next.After.PrngCounter);Equal(first.After.SymbolValues[224],next.After.SymbolValues[224]);current=next.After;
            }
            Equal(3,seen.Count);Equal(first.After.SymbolValues[221],current.SymbolValues[221]);
            Equal(true,planner.Plan(frozen,current,command,local).Replay);
            Reject("PolicyMismatch",()=>SirocoBossFormPlanner.Create(frozen,guideScope,1,policy));
            Reject("InvalidSnapshot",()=>planner.Plan(frozen,first.After with {SymbolValues=first.After.SymbolValues.Add(222,0)},Input(first.After,change),local));
            Reject("InvalidSourceBinding",()=>Bind(p:guide,sl:slots));
            Reject("InvalidSourceBinding",()=>Bind(p:guide with {Mode=LocalRaidMode.Squad},sl:[slot]));
        }));
        foreach(var (name,body) in cases)yield return(name,()=>{body();return Task.CompletedTask;});
    }
}
