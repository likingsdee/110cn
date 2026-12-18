using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidPreyRuntimeFixture
{
    internal static StageSourceSpan Span(string path="initialization-fixture.etc",int first=1,int last=10000)
        =>new(path,first,last,new('A',64));
    internal static StageProgram Fixture(byte type=6,int count=2,int nameLength=0)
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Symbol(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        var dungeons=Enumerable.Range(0,count).Select(n=>new StageDungeonDefinition(new(1000+n),null,
            new(Symbol(100+n,"HP_"+n+new string('x',nameLength)),n+5),n%2==0?StageDungeonState.Open:StageDungeonState.Closed,
            1,null,null,null,null,at)).ToImmutableArray();
        var secondHp=Symbol(900,"PHASE2_HP");
        var first=new StageDefinition(0,"phase0",new("fixture.img",0),null,dungeons,[],[],[],[],[],[],at);
        var second=new StageDefinition(1,"phase1",new("fixture.img",0),null,[new(new(9000),null,new(secondHp,7),StageDungeonState.Hidden,1,null,null,null,null,Span(first:10001,last:20000))],[],[],[],[],[],[],Span(first:10001,last:20000));
        return new(type,new(at.ResourcePath,new('B',64),new('C',64),at.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)},symbols.ToImmutable(),
            new(2,[3600,3600],3600,0,15,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),[first,second],[]);
    }
    internal static StageProgram PreyProgram()
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Sym(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        foreach(var (key,name) in new (int,string)[]{(201,"SLENIKON HP"),(202,"SLENIKON SPEED"),(203,"SLENIKON FROM AREA"),(204,"SLENIKON TO AREA"),(205,"SLENIKON ARRIVAL TIME"),(206,"SLENIKON INVINCIBILITY"),(207,"SLENIKON ARMOR LEVEL"),(220,"4993 MAGIC TOWER SPAWN POSITION"),(221,"4993 MAGIC TOWER SPAWN TIME"),(222,"4994 MAGIC TOWER SPAWN POSITION"),(223,"4994 MAGIC TOWER SPAWN TIME")})Sym(key,name);
        for(int n=1;n<=20;n++){Sym(300+n,$"AREA_{n}");Sym(400+n,$"AREA_{n}_DGN_TYPE");}
        var first=ImmutableArray.CreateBuilder<StageDungeonDefinition>();int hp=50;
        foreach(var (id,type,rate) in new (int,string,int?)[]{(4988,"slenikon defence",200),(4989,"slenikon defence",200),(4990,"slenikon defence",100),(4991,"garden",null),(4992,"garden",null),(4993,"magic tower",null),(4994,"magic tower",null),(4995,"sanctuary",null),(4996,"sanctuary",null),(4997,"sanctuary",null),(4998,"sanctuary",null)})first.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),type=="slenikon defence"?9999:1),StageDungeonState.Open,1,rate,null,null,null,at));
        var second=ImmutableArray.CreateBuilder<StageDungeonDefinition>();
        foreach(var (id,type,state) in new (int,string?,StageDungeonState)[]{(4999,null,StageDungeonState.Closed),(5001,null,StageDungeonState.Closed),(5002,"big garden",StageDungeonState.Open),(5003,"boss",StageDungeonState.Open)})second.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),9999),state,1,null,null,null,null,at));
        StageRule Rule(params StageAction[] actions)=>new(0,null,[],actions.ToImmutableArray(),at);
        var p=Fixture(3);
        var p0=new StageDefinition(0,"phase0",new("fixture.img",0),null,first.ToImmutable(),[],[],[Rule(new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StagePreySpawn(4993,at),new StagePreySpawn(4994,at))],[0],[],[StageMechanic.PreySpawn,StageMechanic.PreySlenikon],at);
        var actions=new[]{(317,5002),(318,4999),(319,5001),(320,5003)}.Select(pair=>(StageAction)new StageSetSymbol(symbols[$"AREA_{pair.Item1-300}"],StageSetOperation.AssignConstant,new StageConstantOperand(pair.Item2),at)).ToArray();
        p0=p0 with {Rules=[Rule(new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StagePreySpawn(4993,at),new StagePreySpawn(4994,at),new StageSetSymbol(symbols["4993 MAGIC TOWER SPAWN POSITION"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4993 MAGIC TOWER SPAWN TIME"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4994 MAGIC TOWER SPAWN POSITION"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StageSetSymbol(symbols["4994 MAGIC TOWER SPAWN TIME"],StageSetOperation.AssignConstant,new StageConstantOperand(0),at),new StagePreyReserveSpawn(4993,360,at),new StagePreyReserveSpawn(4994,360,at))]};
        var p1=new StageDefinition(1,"phase1",new("fixture.img",0),null,second.ToImmutable(),[],[],[Rule(actions)],[0],[],[],at);
        return p with {Symbols=symbols.ToImmutable(),Special=p.Special with {PreyShip=new(10000,[2,17],1300,2000,0,[6000,2000],[],at)},Stages=[p0,p1],RequiredMechanics=[StageMechanic.PreySpawn,StageMechanic.PreySlenikon]};
    }
}

internal static class RaidPreyRuntimeTests
{
    internal sealed record Fixture(StageProgram Program,PreyAreaSpawnDefinition Definition,PreyAreaSpawnPolicy Policy,
        PreyAreaSpawnSnapshot Areas,StageDomainPlanningContext Context,PreyAreaPresence Presence);
    internal static Fixture Fresh()
    {
        var p=RaidPreyRuntimeFixture.PreyProgram();var d=PreyAreaSpawnDefinition.Freeze(p,PreyDungeonTypeBindings.Freeze(p));
        var scope=new StageExecutionScope(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),3,0,1,StageRuntimeKernel.SourceIdentity(p));
        var init=LocalRaidInitialization.Prepare(p,scope,[23],Guid.Parse("33333333-3333-3333-3333-333333333333"),100,DateTimeOffset.FromUnixTimeSeconds(1000),10,123);
        return new(p,d,PreyAreaSpawnPolicy.LocalV1(10,0),init.Mechanics.PreyAreas!,new(scope,10,100,init.Image.Symbols.ToImmutableDictionary(s=>s.Symbol.Key,s=>s.Value),init.Before.Dungeons,null),new(scope,0,[]));
    }
    internal static StageAction[] Actions(Fixture f)=>f.Program.Stages[0].Rules.SelectMany(r=>r.OrderedActions).ToArray();
    internal static StagePreyReserveSpawn Reserve(Fixture f,int id=4993,int delay=180)=>Actions(f).OfType<StagePreyReserveSpawn>().Single(a=>a.RawA==id&&a.RawB==delay);
    internal static StagePreySpawn Spawn(Fixture f,int id=4993)=>Actions(f).OfType<StagePreySpawn>().Single(a=>a.RawValue==id);
    internal static StageSetSymbol Reset(Fixture f,int key)=>Actions(f).OfType<StageSetSymbol>().Single(a=>a.Target.Key==key);
    internal static PreyAreaSpawnPlan Run(Fixture f,PreyAreaSpawnCommand command,PreyAreaPresence? presence=null,
        StageSymbolDelta? delta=null,long tick=100,long unix=1000,Guid? operation=null)
        =>PreyAreaSpawnPlanner.Plan(f.Definition,f.Areas,new(f.Areas.Scope,f.Areas.Version,operation??Guid.NewGuid(),f.Areas.OwnerSeed,
            f.Context with {ClockTick=tick,SymbolDelta=delta},presence??f.Presence,new(tick,unix),command),f.Policy);
    internal static Fixture Apply(Fixture f,PreyAreaSpawnPlan plan,PreyAreaPresence? presence=null,StageSymbolDelta? own=null,long tick=100)
    {
        var symbols=f.Context.Symbols;var dungeons=f.Context.Dungeons;
        foreach(var v in plan.Symbols)symbols=symbols.SetItem(v.Symbol.Key,v.After);
        foreach(var v in plan.Dungeons){symbols=symbols.SetItem(v.HpSymbol.Key,v.HpAfter);dungeons=dungeons.SetItem(v.Dungeon,v.StateAfter);}
        if(own is not null)symbols=symbols.SetItem(own.Symbol.Key,own.After);
        return f with {Areas=plan.After,Presence=presence??f.Presence,Context=f.Context with {ClockTick=tick,Symbols=symbols,Dungeons=dungeons,SymbolDelta=null}};
    }
    internal static (Fixture Fixture,PreyAreaSpawnPlan Plan) Write(Fixture f,int key,long tick=100,long unix=1000)
    {
        var action=Reset(f,key);var delta=new StageSymbolDelta(action.Target,f.Context.Symbols.GetValueOrDefault(key),0);
        var plan=Run(f,new PreyAreaProjectionWrite(action),delta:delta,tick:tick,unix:unix);return(Apply(f,plan,own:delta,tick:tick),plan);
    }
    internal static PreyAreaRunBinding Binding(Fixture f,int dungeon=4991)=>new(f.Areas.Areas.Single(a=>a.Value.Dungeon==dungeon).Key,
        new(dungeon),Guid.Parse("44444444-4444-4444-4444-444444444444"),Guid.Parse("55555555-5555-5555-5555-555555555555"),[23]);
    internal static Fixture Observe(Fixture f,PreyAreaPresence after)
        =>Apply(f,Run(f,new PreyAreaObservePresence(f.Presence,Guid.NewGuid()),after,tick:f.Context.ClockTick,unix:f.Areas.LastUnixSeconds),after,tick:f.Context.ClockTick);
    internal static PreyAreaRunEndProof Proof(Fixture f,PreyAreaRunBinding run,PreyAreaRunEndKind kind=PreyAreaRunEndKind.Cleared,
        PreyAreaTerminalProtection protection=PreyAreaTerminalProtection.Release,Guid? evidence=null)
        =>new(f.Areas.Scope,evidence??Guid.NewGuid(),f.Context.InputVersion,kind,run,f.Presence,protection);
    internal static Fixture SpawnAndReserveNext()
    {
        var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));f=Apply(f,Run(f,new PreyAreaSpawn(Spawn(f)),tick:1900,unix:1180),tick:1900);
        f=Write(f,220,1900,1180).Fixture;f=Write(f,221,1900,1180).Fixture;
        return Apply(f,Run(f,new PreyAreaReserve(Reserve(f)),tick:1900,unix:1180),tick:1900);
    }
    private static void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
    private static void Reject(string code,Action action)=>Check.Throws<PreyAreaSpawnException>(()=>{try{action();}catch(PreyAreaSpawnException e){Check.Equal(code,e.Code);throw;}});
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var (name,body) in SyntheticCases())yield return("Raid Prey runtime: "+name,()=>{body();return Task.CompletedTask;});
    }
    private static IEnumerable<(string,Action)> SyntheticCases()
    {
        yield return("declared reset actions have explicit coverage and foreign spans do not",()=>{var f=Fresh();Eq(true,f.Definition.CanPlan(Reset(f,220)));Eq(true,f.Definition.CanPlan(Reserve(f)));Eq(false,f.Definition.CanPlan(new StageSetSymbol(Reset(f,220).Target,StageSetOperation.AssignConstant,new StageConstantOperand(0),RaidPreyRuntimeFixture.Span("foreign.etc"))));});
        yield return("position then time reset follows both exact VM deltas",()=>{var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));int deadline=f.Areas.Reservations[4993].DeadlineUnixSeconds;long due=f.Areas.Reservations[4993].DueTick;var first=Write(f,220);Eq(0,first.Fixture.Areas.Reservations[4993].TargetArea);Eq(deadline,first.Fixture.Areas.Reservations[4993].DeadlineUnixSeconds);Eq(due,first.Fixture.Areas.Reservations[4993].DueTick);Eq(0,first.Plan.Symbols.Length);var second=Write(first.Fixture,221);Eq(0,second.Fixture.Areas.Reservations.Count);Eq(0,second.Plan.Symbols.Length);Eq(0,second.Fixture.Context.Symbols[220]);Eq(0,second.Fixture.Context.Symbols[221]);});
        yield return("time then position reset is also ordered and complete",()=>{var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));int area=f.Areas.Reservations[4993].TargetArea;f=Write(f,221).Fixture;Eq(area,f.Areas.Reservations[4993].TargetArea);Eq(0,f.Areas.Reservations[4993].DeadlineUnixSeconds);f=Write(f,220).Fixture;Eq(0,f.Areas.Reservations.Count);});
        yield return("half reset never spawns or reserves even after old due clock",()=>{var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));f=Write(f,220).Fixture;Reject("ResetIncomplete",()=>Run(f,new PreyAreaSpawn(Spawn(f)),tick:1900,unix:1180));Reject("ResetIncomplete",()=>Run(f,new PreyAreaReserve(Reserve(f,4994))));});
        yield return("post-spawn zero resets remain valid before a new reservation",()=>{var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));f=Apply(f,Run(f,new PreyAreaSpawn(Spawn(f)),tick:1900,unix:1180),tick:1900);f=Write(f,220,1900,1180).Fixture;f=Write(f,221,1900,1180).Fixture;var plan=Run(f,new PreyAreaReserve(Reserve(f)),tick:1900,unix:1180);Eq(1,plan.After.Reservations.Count);Eq(1360,plan.After.Reservations[4993].DeadlineUnixSeconds);});
        yield return("projection write rejects unrelated or incorrect active delta",()=>{var f=Fresh();var a=Reset(f,220);Reject("InvalidProjectionWrite",()=>Run(f,new PreyAreaProjectionWrite(a)));Reject("InvalidProjectionWrite",()=>Run(f,new PreyAreaProjectionWrite(a),delta:new(a.Target,7,0)));Reject("InvalidProjectionWrite",()=>Run(f,new PreyAreaProjectionWrite(a),delta:new(a.Target,0,1)));});
        yield return("new active runs require an observed owner presence transition",()=>{var f=Fresh();var run=Binding(f);var active=new PreyAreaPresence(f.Areas.Scope,1,[run]);Reject("PresenceConflict",()=>Run(f,new PreyAreaReserve(Reserve(f)),active));var seen=Observe(f,active);Eq(1L,seen.Areas.LastPresenceVersion);Eq(0,seen.Areas.Reservations.Count);});
        yield return("qualified clear alone emits HP zero and Cleared without emptying area",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));var proof=Proof(f,run);var after=new PreyAreaPresence(f.Areas.Scope,2,[]);var plan=Run(f,new PreyAreaRunEnded(proof),after);Eq(1,plan.Dungeons.Length);Eq(0,plan.Dungeons[0].HpAfter);Eq(StageDungeonState.Cleared,plan.Dungeons[0].StateAfter);Eq(0,plan.Areas.Length);Eq(PreyAreaRunEndKind.Cleared,plan.Outcome!.Kind);Eq(run.RunId,plan.Outcome.Run.RunId);Eq(4991,plan.After.Areas[run.Area].Dungeon);});
        yield return("gave up and failed are distinct and preserve current script HP state",()=>{foreach(var kind in new[]{PreyAreaRunEndKind.GaveUp,PreyAreaRunEndKind.Failed}){var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));var plan=Run(f,new PreyAreaRunEnded(Proof(f,run,kind)),new(f.Areas.Scope,2,[]));Eq(0,plan.Dungeons.Length);Eq(kind,plan.Outcome!.Kind);Eq(0,plan.Areas.Length);}});
        yield return("bare terminal IDs and never-observed run cannot authorize clear",()=>{var f=Fresh();var run=Binding(f);Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(PreyAreaRunEndKind.Cleared,run.PartyId,run.RunId)));var fakeObserved=new PreyAreaPresence(f.Areas.Scope,1,[run]);var proof=new PreyAreaRunEndProof(f.Areas.Scope,Guid.NewGuid(),f.Context.InputVersion,PreyAreaRunEndKind.Cleared,run,fakeObserved,PreyAreaTerminalProtection.Release);Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(proof),new(f.Areas.Scope,2,[])));});
        yield return("active run cannot disappear through ordinary observation",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));Reject("InvalidPresenceTransition",()=>Run(f,new PreyAreaObservePresence(f.Presence,Guid.NewGuid()),new(f.Areas.Scope,2,[])));});
        yield return("terminal proof is fenced by scope VM generation run binding and evidence",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));foreach(var proof in new[]{new PreyAreaRunEndProof(f.Areas.Scope with {Epoch=2},Guid.NewGuid(),10,PreyAreaRunEndKind.Cleared,run,f.Presence,PreyAreaTerminalProtection.Release),new PreyAreaRunEndProof(f.Areas.Scope,Guid.Empty,10,PreyAreaRunEndKind.Cleared,run,f.Presence,PreyAreaTerminalProtection.Release),new PreyAreaRunEndProof(f.Areas.Scope,Guid.NewGuid(),9,PreyAreaRunEndKind.Cleared,run,f.Presence,PreyAreaTerminalProtection.Release),Proof(f,run with {RunId=Guid.NewGuid()})})Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(proof),new(f.Areas.Scope,2,[])));});
        yield return("terminal active-after cannot retain its ended run or omit explicit hold",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(Proof(f,run)),new(f.Areas.Scope,2,[run])));Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(Proof(f,run,protection:PreyAreaTerminalProtection.Retain)),new(f.Areas.Scope,2,[])));});
        yield return("terminal hold is separate from active and explicitly released by owner",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));var proof=Proof(f,run,protection:PreyAreaTerminalProtection.Retain);var after=new PreyAreaPresence(f.Areas.Scope,2,[]){PlacementHolds=[new(run,proof.EvidenceId)]};var terminal=Run(f,new PreyAreaRunEnded(proof),after);f=Apply(f,terminal,after);Eq(0,f.Presence.Runs.Length);Eq(1,f.Presence.PlacementHolds.Length);f=Observe(f,new(f.Areas.Scope,3,[]));Eq(3L,f.Areas.LastPresenceVersion);Eq(0,f.Presence.PlacementHolds.Length);});
        yield return("zero reset positions are markers rather than duplicate reserved areas",()=>{var f=Fresh();f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f))));f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f,4994))));f=Write(f,220).Fixture;f=Write(f,222).Fixture;f=Write(f,221).Fixture;f=Write(f,223).Fixture;Eq(0,f.Areas.Reservations.Count);});
        yield return("qualified tower clear close resets then reserve360 follows one prefix",()=>{var f=SpawnAndReserveNext();var run=Binding(f,4993);f=Observe(f,new(f.Areas.Scope,1,[run]));var after=new PreyAreaPresence(f.Areas.Scope,2,[]);var terminal=Run(f,new PreyAreaRunEnded(Proof(f,run)),after,tick:1900,unix:1180);f=Apply(f,terminal,after,tick:1900);f=f with {Context=f.Context with {Dungeons=f.Context.Dungeons.SetItem(new(4993),StageDungeonState.Closed)}};f=Write(f,220,1900,1180).Fixture;f=Write(f,221,1900,1180).Fixture;var next=Run(f,new PreyAreaReserve(Reserve(f,4993,360)),tick:1900,unix:1180);Eq(1540,next.After.Reservations[4993].DeadlineUnixSeconds);Eq(5500L,next.After.Reservations[4993].DueTick);Eq(0,next.Dungeons.Length);Eq(0,f.Context.Symbols[f.Definition.Dungeons[0].Single(d=>d.Id.Value==4993).HpSymbol.Key]);});
        yield return("real terminal hold protects tower relocation until explicit owner release",()=>{var f=SpawnAndReserveNext();var run=Binding(f,4993);f=Observe(f,new(f.Areas.Scope,1,[run]));var proof=Proof(f,run,protection:PreyAreaTerminalProtection.Retain);var after=new PreyAreaPresence(f.Areas.Scope,2,[]){PlacementHolds=[new(run,proof.EvidenceId)]};f=Apply(f,Run(f,new PreyAreaRunEnded(proof),after,tick:1900,unix:1180),after,tick:1900);f=f with {Context=f.Context with {Dungeons=f.Context.Dungeons.SetItem(new(4993),StageDungeonState.Closed)}};f=Write(f,220,1900,1180).Fixture;f=Write(f,221,1900,1180).Fixture;f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f,4993,360)),tick:1900,unix:1180),tick:1900);Reject("ProtectedPresence",()=>Run(f,new PreyAreaSpawn(Spawn(f)),tick:5500,unix:1540));var released=new PreyAreaPresence(f.Areas.Scope,3,[]);f=Apply(f,Run(f,new PreyAreaObservePresence(f.Presence,Guid.NewGuid()),released,tick:5500,unix:1540),released,tick:5500);var spawned=Run(f,new PreyAreaSpawn(Spawn(f)),tick:5500,unix:1540);Eq(1,spawned.Dungeons.Single(d=>d.Dungeon.Value==4993).HpAfter);Eq(StageDungeonState.Open,spawned.Dungeons.Single(d=>d.Dungeon.Value==4993).StateAfter);Eq(1,spawned.After.Areas.Values.Count(a=>a.Dungeon==4993));});
        yield return("exact historical terminal replay survives later owner release and tower relocation",()=>{var f=SpawnAndReserveNext();var run=Binding(f,4993);f=Observe(f,new(f.Areas.Scope,1,[run]));var proof=Proof(f,run,protection:PreyAreaTerminalProtection.Retain);var after=new PreyAreaPresence(f.Areas.Scope,2,[]){PlacementHolds=[new(run,proof.EvidenceId)]};var original=new PreyAreaSpawnInput(f.Areas.Scope,f.Areas.Version,Guid.NewGuid(),f.Areas.OwnerSeed,f.Context,after,new(1900,1180),new PreyAreaRunEnded(proof));var terminal=PreyAreaSpawnPlanner.Plan(f.Definition,f.Areas,original,f.Policy);f=Apply(f,terminal,after,tick:1900);f=f with {Context=f.Context with {Dungeons=f.Context.Dungeons.SetItem(new(4993),StageDungeonState.Closed)}};f=Write(f,220,1900,1180).Fixture;f=Write(f,221,1900,1180).Fixture;f=Apply(f,Run(f,new PreyAreaReserve(Reserve(f,4993,360)),tick:1900,unix:1180),tick:1900);var released=new PreyAreaPresence(f.Areas.Scope,3,[]);f=Apply(f,Run(f,new PreyAreaObservePresence(f.Presence,Guid.NewGuid()),released,tick:5500,unix:1540),released,tick:5500);f=Apply(f,Run(f,new PreyAreaSpawn(Spawn(f)),tick:5500,unix:1540),tick:5500);Eq(0,f.Areas.Areas[run.Area].Dungeon);var replay=PreyAreaSpawnPlanner.Plan(f.Definition,f.Areas,original,f.Policy);Eq(true,replay.Replay);Eq(f.Areas,replay.After);Eq(null,replay.Outcome);Eq(0,replay.Dungeons.Length);Eq(0,replay.Symbols.Length);});
        yield return("malformed qualified binding is rejected before identity serialization",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));var bad=run with {Members=default};var proof=Proof(f,bad);Reject("InvalidRunProof",()=>Run(f,new PreyAreaRunEnded(proof),new(f.Areas.Scope,2,[])));});
        yield return("fresh area initialization cannot import a terminal placement hold",()=>{var f=Fresh();var run=Binding(f);var presence=new PreyAreaPresence(f.Areas.Scope,1,[]){PlacementHolds=[new(run,Guid.NewGuid())]};Reject("InvalidInitialization",()=>PreyAreaSpawnPlanner.Initialize(f.Definition,f.Areas.Scope,123,[23],f.Context with {InputVersion=0},presence,new(100,1000),f.Policy));});
        yield return("terminal receipt replay has no repeated outcome or VM deltas",()=>{var f=Fresh();var run=Binding(f);f=Observe(f,new(f.Areas.Scope,1,[run]));var proof=Proof(f,run);var after=new PreyAreaPresence(f.Areas.Scope,2,[]);var operation=Guid.NewGuid();var input=new PreyAreaSpawnInput(f.Areas.Scope,f.Areas.Version,operation,f.Areas.OwnerSeed,f.Context,f.Presence with {Version=2,Runs=[]},new(100,1000),new PreyAreaRunEnded(proof));var plan=PreyAreaSpawnPlanner.Plan(f.Definition,f.Areas,input,f.Policy);var replay=PreyAreaSpawnPlanner.Plan(f.Definition,plan.After,input,f.Policy);Eq(true,replay.Replay);Eq(0,replay.Dungeons.Length);Eq(0,replay.Symbols.Length);Eq(null,replay.Outcome);});
    }
}
