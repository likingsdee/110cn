using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serve100.Game;


namespace Serve100.Tests;


internal static class RaidPreyPrefixFixture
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


internal static class RaidPreyPrefixTests
{
 public static IEnumerable<(string,Func<Task>)> Cases()
 {foreach(var (name,run) in Scenarios())yield return ("Raid Prey prefix: "+name,()=>{run();return Task.CompletedTask;});}
 private static IEnumerable<(string,Action)> Scenarios()
 {
var at=RaidPreyPrefixFixture.Span();
void Eq<T>(T a,T b)=>Check.Equal(a,b);
void Reject(Action a){try{a();}catch(StageRuntimeException e)when(e.Code=="InvalidDomainPlan"){Check.True(true);return;}throw new Exception("Expected InvalidDomainPlan");}
StageProgram Source()
{
 var p=RaidPreyPrefixFixture.PreyProgram();var inv=p.Symbols["SLENIKON INVINCIBILITY"];
 StagePreyReserveSpawn Reserve(int n,int delay)=>new(n,delay,at);StageSetSymbol Zero(int k)=>new(p.Symbols.Values.Single(s=>s.Key==k),StageSetOperation.AssignConstant,new StageConstantOperand(0),at);
 StageSetTimer Timer(int n,int delay)=>new(new(StageTimerFamily.Ordinary,500,n),delay,at);
 var rules=ImmutableArray.CreateBuilder<StageRule>();
 rules.Add(new(0,null,[new StageSymbolComparison(inv,StageComparison.Equal,0,at)],[new StageSetSymbol(inv,StageSetOperation.AssignConstant,new StageConstantOperand(1),at),Reserve(4993,180),Reserve(4994,180),Timer(4993,180),Timer(4994,180)],at));
 foreach(int n in new[]{4993,4994}){int k=n==4993?220:222;rules.Add(new(rules.Count,new StageTimerEndedEvent(new(StageTimerFamily.Ordinary,500,n),at),[],[new StagePreySpawn(n,at),Zero(k),Zero(k+1),Reserve(n,180),Timer(n,180)],at));}
 foreach(int n in new[]{4993,4994}){int k=n==4993?220:222;rules.Add(new(rules.Count,new StageDungeonEvent(StageDungeonEventKind.StateChanged,new(n),at),[new StageDungeonStateEquals(new(n),StageDungeonState.Cleared,at)],[new StageSetDungeonState(new(n),StageDungeonState.Closed,at),new StageResetTimer(new(StageTimerFamily.Ordinary,500,n),at),Zero(k),Zero(k+1),Reserve(n,360),Timer(n,360)],at));}
 return p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=rules.ToImmutable(),PurePredicateRuleOrdinals=[0]})};
}
(StageProgram P,LocalRaidInitialization Init) Fresh()
{
 var p=Source();var scope=new StageExecutionScope(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),3,0,1,StageRuntimeKernel.SourceIdentity(p));
 return(p,LocalRaidInitialization.Prepare(p,scope,[23],Guid.NewGuid(),100,DateTimeOffset.FromUnixTimeSeconds(1000),10,123));
}
StageRuntimeDependencies Dependencies(StageProgram p,LocalRaidMechanicsPlanner planner)=>new(planner,new Units(StageRuntimeKernel.SourceIdentity(p)),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
(StageExecutionPlan Plan,LocalRaidMechanicsSnapshot Mechanics,LocalRaidMechanicsPlanner Planner,StageRuntimeDependencies Deps) Activate()
{
 var(p,init)=Fresh();var planner=new LocalRaidMechanicsPlanner(p,init.Before,init.Mechanics,init.Image.EvidenceId,10,1000);var deps=Dependencies(p,planner);
 var plan=new StageRuntimeKernel().Plan(p,init.Before,new(init.Before.Scope,0,100,init.Image.EvidenceId,init.Activation(planner)),deps);
 return(plan,planner.Materialize(plan,deps),planner,deps);
}
(StageExecutionPlan Plan,LocalRaidMechanicsSnapshot Mechanics) Tick(StageProgram p,StageExecutionState before,LocalRaidMechanicsSnapshot mechanics,long tick,long unix,StageOwnerFact? fact=null)
{
 var evidence=Guid.NewGuid();var planner=new LocalRaidMechanicsPlanner(p,before,mechanics,evidence,10,unix);var deps=Dependencies(p,planner);
 var plan=new StageRuntimeKernel().Plan(p,before,new(before.Scope,before.Version,tick,evidence,fact??new StageClockFact()),deps);return(plan,planner.Materialize(plan,deps));
}
(StageExecutionPlan Plan,LocalRaidMechanicsPlanner Planner,StageRuntimeDependencies Deps) OrphanBase(bool shipTail)
{
 var p=shipTail?Source():RaidPreyPrefixFixture.Fixture(6);
 if(shipTail){var stage=p.Stages[0];var rule=stage.Rules[0];var inv=p.Symbols["SLENIKON INVINCIBILITY"];p=p with {Stages=p.Stages.SetItem(0,stage with {Rules=stage.Rules.SetItem(0,rule with {OrderedActions=rule.OrderedActions.Add(new StageSetSymbol(inv,StageSetOperation.AssignConstant,new StageConstantOperand(1),at))})})};}
 var scope=new StageExecutionScope(Guid.NewGuid(),1,Guid.NewGuid(),p.RaidType,0,1,StageRuntimeKernel.SourceIdentity(p));var evidence=Guid.NewGuid();
 var init=LocalRaidInitialization.Prepare(p,scope,[23],evidence,100,DateTimeOffset.FromUnixTimeSeconds(1000),10,123);
 var planner=new LocalRaidMechanicsPlanner(p,init.Before,init.Mechanics,evidence,10,1000);var deps=Dependencies(p,planner);
 var plan=new StageRuntimeKernel().Plan(p,init.Before,new(scope,0,100,evidence,init.Activation(planner)),deps);_=planner.Materialize(plan,deps);return(plan,planner,deps);
}
var cases=new List<(string,Action)>();void Case(string n,Action a)=>cases.Add((n,a));
Case("factory stores explicit fresh presence and image binds it",()=>{var(_,x)=Fresh();Eq(true,x.Mechanics.PreyPresence is not null);Eq(0L,x.Mechanics.PreyPresence!.Version);Eq(0,x.Mechanics.PreyPresence.Runs.Length);Eq(0,x.Mechanics.PreyPresence.PlacementHolds.Length);LocalRaidInitialization.ValidateImage(x.Image);var cold=JsonSerializer.Deserialize<LocalRaidInitializationImage>(JsonSerializer.Serialize(x.Image))!;LocalRaidInitialization.ValidateImage(cold);Eq(x.Image.Identity,cold.Identity);try{LocalRaidInitialization.ValidateImage(x.Image with {Mechanics=x.Mechanics with {PreyPresence=null}});throw new Exception("missing image presence accepted");}catch(InvalidDataException){Check.True(true);}});
Case("area planner refuses missing or rebound witness",()=>{var(p,x)=Fresh();Reject(()=>new LocalRaidMechanicsPlanner(p,x.Before,x.Mechanics with {PreyPresence=null},x.Image.EvidenceId,10,1000));Reject(()=>new LocalRaidMechanicsPlanner(p,x.Before,x.Mechanics with {PreyPresence=new(x.Before.Scope,1,[])},x.Image.EvidenceId,10,1000));});
Case("full declared preflight admits only actual fixed P2 source writes",()=>{var(p,x)=Fresh();var planner=new LocalRaidMechanicsPlanner(p,x.Before,x.Mechanics,x.Image.EvidenceId,10,1000);var deps=Dependencies(p,planner);Eq(true,StageRuntimeKernel.Preflight(p,deps).Ready);var a=(StageSetSymbol)p.Stages[1].Rules[0].OrderedActions[0];Eq(true,planner.CanPlan(a));Eq(false,planner.CanPlan(new StageSetSymbol(a.Target,a.Operation,a.Operand,new("foreign",1,1,new('A',64)))));Eq(false,planner.SupportsDungeonTypeCounts);});
Case("real Kernel initialized prefix reserves both source towers",()=>{var a=Activate();Eq(2,a.Mechanics.PreyAreas!.Reservations.Count);Eq(2,a.Plan.After.Timers.Count);Eq(1L,a.Plan.After.Version);Eq(2,a.Plan.OrderedRequests.OfType<LocalRaidPreyAreaEffect>().Count());Eq(0,a.Mechanics.PreyPresence!.Runs.Length);Eq(true,a.Plan.OrderedRequests.OfType<LocalRaidPreyAreaEffect>().All(e=>e.Input.Context.PlannedDomainRequests.IsEmpty));var json=JsonSerializer.Serialize(a.Plan,ReceiptShape.Options());using var doc=JsonDocument.Parse(json);var effect=doc.RootElement.GetProperty("OrderedRequests").EnumerateArray().Single(r=>r.GetProperty("Type").GetString()==typeof(LocalRaidPreyAreaEffect).FullName&&r.GetProperty("Value").GetProperty("SourceAction").GetProperty("Value").GetProperty("RawA").GetInt32()==4993);Eq(180,effect.GetProperty("Value").GetProperty("SourceAction").GetProperty("Value").GetProperty("RawB").GetInt32());Eq(true,System.Text.Encoding.UTF8.GetByteCount(json)<131072);});
Case("real Kernel clock spawns resets and re-reserves ordered core prefix",()=>{var(p,_)=Fresh();var a=Activate();var b=Tick(p,a.Plan.After,a.Mechanics,1900,1180);Eq(2,b.Mechanics.PreyAreas!.Reservations.Count);Eq(2,b.Mechanics.PreyAreas.Areas.Values.Count(a=>a.Dungeon is 4993 or 4994));Eq(1360,b.Mechanics.PreyAreas.Reservations[4993].DeadlineUnixSeconds);Eq(8,b.Plan.OrderedRequests.OfType<LocalRaidPreyAreaEffect>().Count());Eq(2L,b.Plan.After.Version);});
Case("typed prefix effect evidence source and before cannot rebind",()=>{var a=Activate();var effect=a.Plan.OrderedRequests.OfType<LocalRaidPreyAreaEffect>().First();var index=a.Plan.OrderedRequests.IndexOf(effect);foreach(var bad in new[]{effect with {EvidenceId=Guid.NewGuid()},effect with {BindingIdentity=new('0',64)},effect with {Scope=effect.Scope with {Epoch=2}},effect with {Before=effect.Plan.After}})Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.SetItem(index,bad)},a.Deps));int orphanAccepted=0;foreach(bool shipTail in new[]{false,true}){var b=OrphanBase(shipTail);if(shipTail)Eq(true,b.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().Last() is LocalRaidShipEffect);else Eq(0,b.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().Count());var dungeon=shipTail?new StageDungeonId(4991):new StageDungeonId(1000);var state=b.Plan.After.Dungeons[dungeon];var orphan=new StageDomainDungeonStateValueRequest(dungeon,state,StageDungeonState.Closed,b.Planner.Identity);try{_=b.Planner.Materialize(b.Plan with {OrderedRequests=b.Plan.OrderedRequests.Add(orphan)},b.Deps);orphanAccepted++;Console.WriteLine("ORPHAN ACCEPTED after "+(shipTail?"real non-Prey Ship producer":"zero domain producer"));}catch(StageRuntimeException e)when(e.Code=="InvalidDomainPlan"){Check.True(true);}Eq(state,b.Plan.After.Dungeons[dungeon]);}Eq(0,orphanAccepted);});
Case("Materialize one core replay refuses last-effect payload tamper",()=>{var a=Activate();var effect=a.Plan.OrderedRequests.OfType<LocalRaidPreyAreaEffect>().Last();foreach(var bad in new[]{effect with {Plan=effect.Plan with {Symbols=[]}},effect with {Plan=effect.Plan with {After=effect.Plan.After with {DrawCounter=effect.Plan.After.DrawCounter+1}}}})Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.SetItem(a.Plan.OrderedRequests.IndexOf(effect),bad)},a.Deps));});
Case("exact current source target is never returned as a calculated write",()=>{var(p,_)=Fresh();var a=Activate();var b=Tick(p,a.Plan.After,a.Mechanics,1900,1180);var requests=b.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().ToArray();foreach(var effect in requests.OfType<LocalRaidPreyAreaEffect>().Where(e=>e.Input.Context.SymbolDelta is not null)){int i=Array.IndexOf(requests,effect);var next=requests.Skip(i+1).TakeWhile(r=>r is not LocalRaidPreyAreaEffect);Eq(false,next.OfType<StageDomainSymbolValueRequest>().Any(v=>v.Symbol==effect.Input.Context.SymbolDelta!.Symbol));}Eq(true,requests.OfType<LocalRaidPreyAreaEffect>().All(e=>!e.Plan.RuntimeReady));});
Case("qualified core clear then real Kernel close reset360 respawn restores HP state",()=>
{
 var(p,_)=Fresh();var a=Activate();var b=Tick(p,a.Plan.After,a.Mechanics,1900,1180);var areas=b.Mechanics.PreyAreas!;var presence=b.Mechanics.PreyPresence!;
 var d=PreyAreaSpawnDefinition.Freeze(p,PreyDungeonTypeBindings.Freeze(p));var policy=PreyAreaSpawnPolicy.LocalV1(10,0);var ctx=new StageDomainPlanningContext(b.Plan.After.Scope,b.Plan.After.Version,1900,b.Plan.After.Symbols,b.Plan.After.Dungeons,null);
 var run=new PreyAreaRunBinding(areas.Areas.Single(x=>x.Value.Dungeon==4993).Key,new(4993),Guid.NewGuid(),Guid.NewGuid(),[23]);var active=new PreyAreaPresence(areas.Scope,1,[run]);
 var observed=PreyAreaSpawnPlanner.Plan(d,areas,new(areas.Scope,areas.Version,Guid.NewGuid(),areas.OwnerSeed,ctx,active,new(1900,1180),new PreyAreaObservePresence(presence,Guid.NewGuid())),policy);
 var released=new PreyAreaPresence(areas.Scope,2,[]);var proof=new PreyAreaRunEndProof(areas.Scope,Guid.NewGuid(),ctx.InputVersion,PreyAreaRunEndKind.Cleared,run,active,PreyAreaTerminalProtection.Release);
 var terminal=PreyAreaSpawnPlanner.Plan(d,observed.After,new(areas.Scope,observed.After.Version,Guid.NewGuid(),areas.OwnerSeed,ctx,released,new(1900,1180),new PreyAreaRunEnded(proof)),policy);
 Eq(PreyAreaRunEndKind.Cleared,terminal.Outcome!.Kind);var hp=terminal.Dungeons.Single();Eq(0,hp.HpAfter);
 // Controlled owner hook uses actual qualified-core HP output; real Kernel
 // applies the owner state occurrence and source close/reset rules.
 var ownerBefore=b.Plan.After with {Symbols=b.Plan.After.Symbols.SetItem(hp.HpSymbol.Key,hp.HpAfter)};
 var ownerMechanics=b.Mechanics with {PreyAreas=terminal.After,PreyPresence=released};
 var closed=Tick(p,ownerBefore,ownerMechanics,1900,1180,new StageOwnerDungeonState(new(4993),hp.StateAfter));
 Eq(StageDungeonState.Closed,closed.Plan.After.Dungeons[new(4993)]);Eq(1540,closed.Mechanics.PreyAreas!.Reservations[4993].DeadlineUnixSeconds);
 var respawn=Tick(p,closed.Plan.After,closed.Mechanics,5500,1540);Eq(1,respawn.Plan.After.Symbols[hp.HpSymbol.Key]);Eq(StageDungeonState.Open,respawn.Plan.After.Dungeons[new(4993)]);Eq(true,respawn.Plan.OrderedRequests.OfType<StageDomainDungeonStateValueRequest>().Any(r=>r.Dungeon.Value==4993&&r.Before==StageDungeonState.Closed&&r.After==StageDungeonState.Open));
 var stateRequest=respawn.Plan.OrderedRequests.OfType<StageDomainDungeonStateValueRequest>().Single(r=>r.Dungeon.Value==4993);
 var validator=new LocalRaidMechanicsPlanner(p,closed.Plan.After,closed.Mechanics,respawn.Plan.EvidenceId,10,1540);var deps=Dependencies(p,validator);_=validator.Materialize(respawn.Plan,deps);
 Reject(()=>validator.Materialize(respawn.Plan with {OrderedRequests=respawn.Plan.OrderedRequests.Add(stateRequest)},deps));
 int si=respawn.Plan.OrderedRequests.IndexOf(stateRequest),hi=respawn.Plan.OrderedRequests.IndexOf(respawn.Plan.OrderedRequests.OfType<StageDomainSymbolValueRequest>().Single(value=>value.Symbol==hp.HpSymbol));
 var swapped=respawn.Plan.OrderedRequests.SetItem(hi,stateRequest).SetItem(si,respawn.Plan.OrderedRequests[hi]);Reject(()=>validator.Materialize(respawn.Plan with {OrderedRequests=swapped},deps));
 Reject(()=>validator.Materialize(respawn.Plan with {OrderedRequests=respawn.Plan.OrderedRequests.SetItem(si,stateRequest with {Before=StageDungeonState.Open})},deps));

});
Case("current source scope and cancellation remain exact",()=>{var(p,x)=Fresh();var planner=new LocalRaidMechanicsPlanner(p,x.Before,x.Mechanics,x.Image.EvidenceId,10,1000);using var stop=new CancellationTokenSource();stop.Cancel();try{_=planner.Plan(new(x.Before.Scope,0,100,x.Image.Symbols.ToImmutableDictionary(s=>s.Symbol.Key,s=>s.Value),x.Before.Dungeons,null),p.Stages[0].Rules[0].OrderedActions[1],stop.Token);throw new Exception("cancel accepted");}catch(OperationCanceledException){Check.True(true);}Eq(false,planner.CanPlan(new StagePreyReserveSpawn(4993,181,at)));});

 return cases;
 }
private sealed class Units(string source):IStageRuntimeClockUnits
{
 public string Identity=>"SyntheticLocalSeconds10V1/"+source;public bool AppliesTo(StageProgram p)=>source==StageRuntimeKernel.SourceIdentity(p);public bool SupportsTimer(StageTimerFamily f)=>true;public bool SupportsDeferredState=>true;
 public long TimerDelayTicks(StageTimerKey key,int raw)=>checked((long)raw*10);public long DungeonStateDelayTicks(StageDungeonId d,int raw)=>checked((long)raw*10);
}
// Exact producer envelope convention; typed domain payload stays opaque to cold
// projection. Numeric key converters match the admission producer's contract.
private static class ReceiptShape
{
 internal static JsonSerializerOptions Options(){var o=new JsonSerializerOptions();o.Converters.Add(new Envelope<StageRuntimeRequest>());o.Converters.Add(new Envelope<StageRuntimeDomainRequest>());o.Converters.Add(new Envelope<StageAction>());o.Converters.Add(new Dungeon());o.Converters.Add(new Timer());return o;}
 private sealed class Envelope<T>:JsonConverter<T> where T:class
 {public override T Read(ref Utf8JsonReader r,Type t,JsonSerializerOptions o)=>throw new NotSupportedException();public override void Write(Utf8JsonWriter w,T v,JsonSerializerOptions o){w.WriteStartObject();w.WriteString("Type",v.GetType().FullName);w.WritePropertyName("Value");JsonSerializer.Serialize(w,v,v.GetType(),o);w.WriteEndObject();}}
 private sealed class Dungeon:JsonConverter<StageDungeonId>
 {public override StageDungeonId Read(ref Utf8JsonReader r,Type t,JsonSerializerOptions o)=>new(r.GetInt32());public override void Write(Utf8JsonWriter w,StageDungeonId v,JsonSerializerOptions o)=>w.WriteNumberValue(v.Value);public override void WriteAsPropertyName(Utf8JsonWriter w,StageDungeonId v,JsonSerializerOptions o)=>w.WritePropertyName(v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));}
 private sealed class Timer:JsonConverter<StageTimerKey>
 {public override StageTimerKey Read(ref Utf8JsonReader r,Type t,JsonSerializerOptions o)=>throw new NotSupportedException();public override void Write(Utf8JsonWriter w,StageTimerKey v,JsonSerializerOptions o){w.WriteStartArray();w.WriteNumberValue((int)v.Family);w.WriteNumberValue(v.RawA);w.WriteNumberValue(v.RawB);w.WriteEndArray();}public override void WriteAsPropertyName(Utf8JsonWriter w,StageTimerKey v,JsonSerializerOptions o)=>w.WritePropertyName($"{(int)v.Family}:{v.RawA}:{v.RawB}");}
}

}
