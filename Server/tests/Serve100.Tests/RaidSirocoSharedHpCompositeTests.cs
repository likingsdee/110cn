using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;

// Fully synthetic calculation/VM tests. No live phase1 owner, C654 producer,
// admission, actor HP, SQL or actual full RuntimeReady is asserted.
internal static class RaidSirocoSharedHpCompositeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var cases=new List<(string,Action)>();
        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(Action body)
        {try{body();}catch(Exception e)when(e is StageRuntimeException or InvalidDataException or SirocoSharedHpException){Check.True(true);return;}Check.True(false,"Expected bounded rejection");}
        void Add(string name,Action test)=>cases.Add((name,test));
Fixture F()=>new();
Add("explicit phase1 factory binds stable identity and preserves absent values",()=>
{var f=F();var missing=f.Planner(f.Before,f.Empty);var fresh=f.Fresh();Eq(missing.Identity,fresh.Planner.Identity);Eq(0,fresh.Mechanics.SirocoSharedHp!.Values.Count);Eq(true,fresh.Planner.CoversMechanic(StageMechanic.SirocoSharedHp));Eq(true,StageRuntimeKernel.Preflight(f.Program,f.Deps(fresh.Planner)).Ready);Eq(0L,fresh.Mechanics.SirocoSharedHp.Version);});
Add("actual Kernel source SUB FIFO retains negative intermediate then source SET1",()=>
{var f=F();var active=f.Activate();var (state,mechanics)=f.Counters(active.Plan.After,active.After);var p=f.Planner(state,mechanics,1001);var plan=f.Kernel.Plan(f.Program,state,new(f.Scope,state.Version,101,f.Evidence,new StageClockFact()),f.Deps(p));var after=p.Materialize(plan,f.Deps(p));var effects=plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().ToArray();Eq("6000,1000,-5000,1",string.Join(',',effects.Select(e=>e.Plan.After.Values[226])));Eq(1,plan.After.Symbols[226]);Eq(1,after.SirocoSharedHp!.Values[226]);Eq(5L,after.SirocoSharedHp.Version);Eq(0,plan.OrderedRequests.OfType<StageStorageOnlySymbolRequest>().Count());Eq(true,effects.All(e=>e.Input.Report is null&&e.Input.Frame.StageVersion==state.Version&&e.Input.Frame.Moment.Tick==101));Eq(1L,mechanics.SirocoSharedHp!.Version);});
Add("Giveup explicit SET0 preserves VM presence and resets exactly one source slot",()=>
{var f=F();var active=f.Activate();var p=f.Planner(active.Plan.After,active.After);var plan=f.Kernel.Plan(f.Program,active.Plan.After,new(f.Scope,active.Plan.After.Version,100,f.Evidence,new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(100000269))),f.Deps(p));var after=p.Materialize(plan,f.Deps(p));Eq(true,plan.After.Symbols.ContainsKey(227));Eq(0,plan.After.Symbols[227]);Eq(1L,after.SirocoSharedHp!.Streams[227].ResetGeneration);Eq(0L,after.SirocoSharedHp.Streams[228].ResetGeneration);Eq(false,after.SirocoSharedHp.Values.ContainsKey(228));Eq(10000,after.SirocoSharedHp.Values[226]);Eq(0,plan.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());});
Add("missing child remains uncovered and Kernel refuses before activation",()=>
{var f=F();var p=f.Planner(f.Before,f.Empty);Eq(false,p.CoversMechanic(StageMechanic.SirocoSharedHp));Eq(false,p.CanPlan(f.SharedAction));Eq(false,StageRuntimeKernel.Preflight(f.Program,f.Deps(p)).Ready);Reject(()=>f.Kernel.Plan(f.Program,f.Before,new(f.Scope,0,100,f.Evidence,new StageActivationFact()),f.Deps(p)));});
Add("owner explicit missing zero records presence without a fake changed event",()=>
{var f=F();var p=f.Program with {Special=f.Program.Special with {SharedHp=[]},Stages=f.Program.Stages.Select(s=>s with {Rules=[],PurePredicateRuleOrdinals=[],RequiredMechanics=[]}).ToImmutableArray()};var scope=f.Scope with {StageIndex=0,SourceIdentity=StageRuntimeKernel.SourceIdentity(p)};var before=StageRuntimeKernel.Create(p,scope);var deps=new StageRuntimeDependencies(null,LocalRaidClockUnits.LocalSeconds(p,1),[StageMechanic.AuthoritativeSymbolInputs]);var plan=f.Kernel.Plan(p,before,new(scope,0,100,f.Evidence,new StageOwnerSymbolValue(p.Symbols["2PHASE INIT"],0)),deps);Eq(true,plan.After.Symbols.ContainsKey(106));Eq(0,plan.After.Symbols[106]);Eq(0,plan.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());});
Add("Plan folds exact same-batch prefix and rejects changed before ordinal source evidence registry",()=>
{
 var f=F();var active=f.Activate();var e=active.Plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().Single();var prefix=active.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().ToImmutableList();
 var context=new StageDomainPlanningContext(f.Scope,0,100,active.Plan.After.Symbols,active.Plan.After.Dungeons,new(f.Hp,10000,10000)){PlannedDomainRequests=prefix};
 var good=active.Planner.Plan(context,f.SharedAction,default).OfType<LocalRaidSirocoSharedHpEffect>().Single();Eq(1L,good.Before.Version);Eq(2L,good.Plan.After.Version);Eq(prefix.Count,good.PrefixOrdinal);
 var badInput=new SirocoSharedHpInput(e.Input.Scope,e.Input.ExpectedVersion+1,e.Input.OperationId,e.Input.EvidenceId,e.Input.RegistryIdentity,e.Input.Frame,e.Input.Action,e.Input.Delta);
 foreach(var bad in new[]{e with {PrefixOrdinal=e.PrefixOrdinal+1},e with {EvidenceId=Guid.NewGuid()},e with {BindingIdentity=new('0',64)},e with {Input=badInput},e with {Before=e.Before with {Version=99}},e with {Plan=e.Plan with {After=e.Plan.After with {Values=e.Plan.After.Values.SetItem(226,9999)}}},
   e with {Input=new(e.Input.Scope,e.Input.ExpectedVersion,e.Input.OperationId,e.Input.EvidenceId,e.Input.RegistryIdentity,e.Input.Frame,((StageSetSymbol)e.Input.Action!) with {At=e.Input.Action!.Source with {ResourcePath="foreign"}},e.Input.Delta)}})
     Reject(()=>active.Planner.Plan(context with {PlannedDomainRequests=prefix.Replace(e,bad)},f.SharedAction,default));
});
Add("Materialize rejects orphan wrapper missing action and bare child effect",()=>
{var f=F();var a=f.Activate();var e=a.Plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().Single();Reject(()=>a.Planner.Materialize(a.Plan with {Actions=a.Plan.Actions.Where(x=>x.Action!=e.Input.Action).ToImmutableArray()},f.Deps(a.Planner)));Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.Replace(e,e.Plan.Effects.Single())},f.Deps(a.Planner)));Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.Remove(e)},f.Deps(a.Planner)));Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.Replace(e,e with {Plan=e.Plan with {After=e.Plan.After with {Values=e.Plan.After.Values.SetItem(226,9999)}}})},f.Deps(a.Planner)));});
Add("Plan rejects a reconstructed valid child wrapper without same-planner issuance",()=>
{var f=F();var a=f.Activate();var e=a.Plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().Single();var prefix=a.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().ToImmutableList();var orphan=new LocalRaidSirocoSharedHpEffect(e.Scope,e.StageVersion,e.EvidenceId,e.BindingIdentity,e.PrefixOrdinal,e.Before,e.Input,e.Plan);var context=new StageDomainPlanningContext(f.Scope,0,100,a.Plan.After.Symbols,a.Plan.After.Dungeons,new(f.Hp,10000,10000)){PlannedDomainRequests=prefix.Replace(e,orphan)};Reject(()=>a.Planner.Plan(context,f.SharedAction,default));});
Add("wrong phase hidden shared child is rejected by planner and phase0 image validator",()=>
{var f=F();var a=f.Fresh();var scope0=f.Scope with {StageIndex=0,PhaseGeneration=1};var zero=StageRuntimeKernel.Create(f.Program,scope0);Reject(()=>f.Planner(zero,new(scope0,[23]){SirocoSharedHp=a.Mechanics.SirocoSharedHp}));var image=LocalRaidInitialization.Prepare(f.Program,scope0,[23],f.Evidence,100,DateTimeOffset.FromUnixTimeSeconds(1000),1,1).Image;Reject(()=>LocalRaidInitialization.ValidateImage(image with {Mechanics=image.Mechanics with {SirocoSharedHp=a.Mechanics.SirocoSharedHp}}));});
Add("fresh factory cannot discard existing history or rebind current source clock",()=>
{var f=F();var a=f.Activate();Reject(()=>LocalRaidMechanicsPlanner.CreateFreshSirocoSharedHp(f.Program,a.Plan.After,a.After,f.Evidence,1,1000,f.Forms));Reject(()=>f.Planner(a.Plan.After,a.After with {SirocoSharedHp=a.After.SirocoSharedHp! with {BindingIdentity=new('0',64)}}));Reject(()=>f.Planner(a.Plan.After,a.After with {SirocoSharedHp=a.After.SirocoSharedHp! with {Values=a.After.SirocoSharedHp!.Values.SetItem(226,9999)}}));Reject(()=>f.Planner(a.Plan.After,a.After,999));});
Add("issuance is ephemeral same-planner only and source frequency bindings remain exact",()=>
{var f=F();var a=f.Activate();var prefix=a.Plan.OrderedRequests.OfType<StageRuntimeDomainRequest>().ToImmutableList();var context=new StageDomainPlanningContext(f.Scope,0,100,a.Plan.After.Symbols,a.Plan.After.Dungeons,new(f.Hp,10000,10000)){PlannedDomainRequests=prefix};var other=f.Planner(f.Before,a.Before);Eq(a.Planner.Identity,other.Identity);Reject(()=>other.Plan(context,f.SharedAction,default));Reject(()=>new LocalRaidMechanicsPlanner(f.Program,a.Plan.After,a.After,f.Evidence,2,1000,f.Forms));var foreign=f.Program with {Source=f.Program.Source with {RuleEntrySha256=new('0',64)}};Reject(()=>new LocalRaidMechanicsPlanner(foreign,a.Plan.After,a.After,f.Evidence,1,1000,f.Forms));var properties=System.Text.Json.JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalRaidSirocoSharedHpEffect)).Properties.Select(p=>p.Name).ToArray();Eq(false,properties.Any(n=>n is "Issuer" or "IssuedBefore" or "IssuedInput" or "IssuedPlan"));});
Add("cancelled composite planning and materialization never mutate captured state",()=>
{var f=F();var a=f.Activate();using var stop=new CancellationTokenSource();stop.Cancel();try{a.Planner.Materialize(a.Plan,f.Deps(a.Planner),stop.Token);throw new Exception("cancel accepted");}catch(OperationCanceledException){Check.True(true);}Eq(0,f.Before.Symbols.Count);Eq(0L,a.Before.SirocoSharedHp!.Version);});
Add("real initialized phase0 source missing SET0 survives Admission pending and cold committed projection",()=>
{var i=PresenceInput();Eq(true,i.InitialPlan.After.Symbols.ContainsKey(106));Eq(0,i.InitialPlan.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());var p=LocalRaidAdmissionRules.Plan(i);Eq(2U,p.Assets.Items.Single().Count);var saved=Saved(i,p);var cold=LocalRaidAdmissionRules.ReadCommitted(saved.Account,saved.Assets,i.Raid.RaidId);Eq(p.Receipt.IntentIdentity,cold.IntentIdentity);Eq(true,cold.ActivationInput.Contains("StageSymbolPresenceRecordedRequest",StringComparison.Ordinal));});
Add("initialized zero presence cannot vanish or change in a rebound cold receipt",()=>
{var i=PresenceInput();var p=LocalRaidAdmissionRules.Plan(i);var saved=Saved(i,p);string key=LocalRaidAdmissionRules.Key(i.Raid.RaidId);var envelope=System.Text.Json.Nodes.JsonNode.Parse(p.Receipt.ActivationInput)!;envelope["Plan"]!["After"]!["Symbols"]!.AsObject().Remove("106");var changed=Rebound(p.Receipt,envelope);var receipt=saved.Assets.Receipts[key] with {Input=Canonical(System.Text.Json.JsonSerializer.SerializeToElement(changed))};Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(key,receipt)},i.Raid.RaidId));Eq(2U,saved.Assets.Items.Single().Count);});
Add("same-planner reissue with false full VM dungeon or unrelated symbol prefix rejects",()=>
{var f=F();var a=f.Activate();var e=a.Plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().Single();var prefix=a.Plan.OrderedRequests.TakeWhile(r=>!ReferenceEquals(r,e)).OfType<StageRuntimeDomainRequest>().ToImmutableList();foreach(bool dungeon in new[]{true,false}){var frame=e.Input.Frame;var context=new StageDomainPlanningContext(f.Scope,0,100,dungeon?frame.Symbols:frame.Symbols.SetItem(106,99),dungeon?frame.Dungeons.SetItem(new(100000269),StageDungeonState.Closed):frame.Dungeons,e.Input.Delta){PlannedDomainRequests=prefix};var replacement=a.Planner.Plan(context,e.Input.Action!,default).OfType<LocalRaidSirocoSharedHpEffect>().Single();Reject(()=>a.Planner.Materialize(a.Plan with {OrderedRequests=a.Plan.OrderedRequests.Replace(e,replacement)},f.Deps(a.Planner)));}});
Add("canonical cold presence deletion value name duplicate and phaseclear rebound reject projection",()=>
{
 var i=PresenceInput();var p=LocalRaidAdmissionRules.Plan(i);var saved=Saved(i,p);string key=LocalRaidAdmissionRules.Key(i.Raid.RaidId);
 Eq(saved.Assets.Receipts[key].Input,Canonical(System.Text.Json.JsonSerializer.SerializeToElement(p.Receipt)));
 foreach(int mode in Enumerable.Range(0,5))
 {
  var root=System.Text.Json.Nodes.JsonNode.Parse(p.Receipt.ActivationInput)!;var requests=root["Plan"]!["OrderedRequests"]!.AsArray();int index=Enumerable.Range(0,requests.Count).Single(n=>requests[n]!["Type"]!.GetValue<string>()==typeof(StageSymbolPresenceRecordedRequest).FullName);var presence=requests[index]!;
  if(mode==0)requests.RemoveAt(index);else if(mode==1)presence["Value"]!["Value"]=1;else if(mode==2)presence["Value"]!["Symbol"]!["Name"]="foreign";else if(mode==3)requests.Insert(index,presence.DeepClone());
  else requests.Insert(index,System.Text.Json.Nodes.JsonNode.Parse("{\"Type\":\"Serve100.Game.StagePhaseClearedRequest\",\"Value\":{}}"));
  var changed=Rebound(p.Receipt,root);var assets=saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(key,saved.Assets.Receipts[key] with {Input=Canonical(System.Text.Json.JsonSerializer.SerializeToElement(changed))})};
  try{LocalRaidAdmissionRules.ReadCommitted(saved.Account,assets,i.Raid.RaidId);throw new Exception("Expected projection rejection");}catch(InvalidDataException e){Eq(true,e.Message.StartsWith("Initial VM projection:",StringComparison.Ordinal));}
 }
});
Add("existing explicit zero is not re-recorded and materialized shared clock effects remain publishable",()=>
{var i=PresenceInput();Eq(1,i.InitialPlan.OrderedRequests.OfType<StageSymbolPresenceRecordedRequest>().Count());var original=(LocalRaidMechanicsPlanner)i.Dependencies.Domain!;var current=new LocalRaidMechanicsPlanner(i.Program,i.InitialPlan.After,original.Materialize(i.InitialPlan,i.Dependencies),Guid.NewGuid(),1,1000);var deps=i.Dependencies with {Domain=current};var plan=new StageRuntimeKernel().Plan(i.Program,i.InitialPlan.After,new(i.InitialBefore.Scope,1,100,current.EvidenceId,new StageOwnerSymbolValue(i.Program.Symbols["2PHASE INIT"],0)),deps);Eq(0,plan.OrderedRequests.OfType<StageSymbolPresenceRecordedRequest>().Count());Eq(0,plan.OrderedRequests.OfType<StageSymbolChangedRequest>().Count());var f=F();var a=f.Activate();var planner=f.Planner(a.Plan.After,a.After);var giveup=f.Kernel.Plan(f.Program,a.Plan.After,new(f.Scope,1,100,f.Evidence,new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(100000269))),f.Deps(planner));_=planner.Materialize(giveup,f.Deps(planner));Eq(1,giveup.OrderedRequests.OfType<StageSymbolPresenceRecordedRequest>().Count());Eq(true,LocalRaidClockRules.CanPublish(giveup));});

LocalRaidAdmissionInput PresenceInput()
{
 var p=SirocoSharedHpCompositeSources.Program();var span=p.Stages[0].Source;var s=p.Symbols["2PHASE INIT"];var rule=new StageRule(0,null,[],[new StageSetSymbol(s,StageSetOperation.AssignConstant,new StageConstantOperand(0),span)],span);
 p=p with {Special=p.Special with {SharedHp=[]},Stages=[p.Stages[0] with {Rules=[rule],PurePredicateRuleOrdinals=[0]},p.Stages[1] with {Rules=[],PurePredicateRuleOrdinals=[],RequiredMechanics=[]}]};
 var owner=Guid.Parse("11111111-1111-1111-1111-111111111111");var raidId=Guid.Parse("22222222-2222-2222-2222-222222222222");
 var actor=new LocalCharacter(23,0,"PRESENCE",0,100,1,12,new(ImmutableDictionary<string,long>.Empty),83,2,900,260,5,0,new('A',64))
 {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80},Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)}}};
 var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
 var row=new LocalItemAsset(Guid.Parse("44444444-4444-4444-4444-444444444444"),new(501,LocalItemKind.Stackable,65,120,ushort.MaxValue,100000,0,1,1,new('C',64)),3,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
 var assets=new LocalAssetsSnapshot(owner,1,23,12,[]){Items=[row]};
 var lobby=new LocalRaidLobbyDefinition(6,67,100,12422,new(83,1,800,200,5),new(83,2,900,260,5),767,768,1,12,true,false,new('D',64)){NormalEntryCosts=[new(501,1)],MaximumParties=3};
 var channel=new LocalChannelState(LocalChannelKind.Siroco,true,lobby.WaitingPoint){SelectionGeneration=9};
 var raid=new LocalRaidState(owner,1,23,9,raidId,1,6,LocalRaidMode.Normal,LocalRaidPhase.Preparing,[65],1,23,[23],lobby.SourceHash);
 var scope=new StageExecutionScope(owner,1,raidId,6,0,1,StageRuntimeKernel.SourceIdentity(p));var evidence=Guid.Parse("33333333-3333-3333-3333-333333333333");var utc=DateTimeOffset.FromUnixTimeSeconds(1000);
 var init=LocalRaidInitialization.Prepare(p,scope,[23],evidence,100,utc,1,1);var planner=new LocalRaidMechanicsPlanner(p,init.Before,init.Mechanics,evidence,1,1000);
 var deps=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(p,1),[StageMechanic.AuthoritativeSymbolInputs,StageMechanic.AuthoritativeDungeonEvents]);
 var plan=new StageRuntimeKernel().Plan(p,init.Before,new(scope,0,100,evidence,init.Activation(planner)),deps);_=planner.Materialize(plan,deps);
 return new(account,assets,channel,raid,lobby,p,init.Before,plan,deps,utc);
}
(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Saved(LocalRaidAdmissionInput i,LocalRaidAdmissionPlan p)
{var actor=i.Account.Selected! with {Revision=p.Receipt.RevisionAfter};string key=LocalRaidAdmissionRules.Key(i.Raid.RaidId);return(i.Account with {Selected=actor,Characters=[actor]},p.Assets with {Revision=actor.Revision,Receipts=p.Assets.Receipts.SetItem(key,p.Assets.Receipts[key] with {Revision=actor.Revision})});}
string Canonical(System.Text.Json.JsonElement value)
{using var stream=new MemoryStream();using(var writer=new System.Text.Json.Utf8JsonWriter(stream))Write(writer,value);return System.Text.Encoding.UTF8.GetString(stream.ToArray());
 void Write(System.Text.Json.Utf8JsonWriter w,System.Text.Json.JsonElement e){if(e.ValueKind==System.Text.Json.JsonValueKind.Object){w.WriteStartObject();foreach(var field in e.EnumerateObject().OrderBy(f=>f.Name,StringComparer.Ordinal)){w.WritePropertyName(field.Name);Write(w,field.Value);}w.WriteEndObject();}else if(e.ValueKind==System.Text.Json.JsonValueKind.Array){w.WriteStartArray();foreach(var item in e.EnumerateArray())Write(w,item);w.WriteEndArray();}else e.WriteTo(w);}}
LocalRaidAdmissionReceipt Rebound(LocalRaidAdmissionReceipt r,System.Text.Json.Nodes.JsonNode envelope)
{string activation=Canonical(System.Text.Json.JsonSerializer.SerializeToElement(envelope));string Digest(string value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));r=r with {ActivationInput=activation,ActivationSha256=Digest(activation),IntentIdentity=""};return r with {IntentIdentity=Digest(Canonical(System.Text.Json.JsonSerializer.SerializeToElement(r)))};}

        foreach(var(name,test)in cases)yield return(name,()=>{test();return Task.CompletedTask;});
    }
private sealed class Fixture
{
 internal StageProgram Program{get;}=SirocoSharedHpCompositeSources.Program();internal SirocoBossFormSourceBindings Forms{get;}
 internal StageExecutionScope Scope{get;}internal StageExecutionState Before{get;}internal LocalRaidMechanicsSnapshot Empty{get;}
 internal Guid Evidence{get;}=Guid.Parse("33333333-3333-3333-3333-333333333333");internal StageRuntimeKernel Kernel{get;}=new();
 internal StageSymbol Hp=>Program.Symbols["SIROCO HP"];internal StageAction SharedAction=>Program.Stages[1].Rules[0].OrderedActions[1];
 internal Fixture(){Forms=SirocoSharedHpCompositeSources.Forms(Program);Scope=new(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,Guid.Parse("22222222-2222-2222-2222-222222222222"),6,1,2,StageRuntimeKernel.SourceIdentity(Program));Before=StageRuntimeKernel.Create(Program,Scope);Empty=new(Scope,[23]);}
 internal LocalRaidMechanicsPlanner Planner(StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics,long unix=1000)=>new(Program,stage,mechanics,Evidence,1,unix,Forms);
 internal StageRuntimeDependencies Deps(LocalRaidMechanicsPlanner p)=>new(p,LocalRaidClockUnits.LocalSeconds(Program,1),[StageMechanic.AuthoritativeSymbolInputs,StageMechanic.AuthoritativeDungeonEvents]);
 internal LocalRaidSirocoSharedHpPreparation Fresh()=>LocalRaidMechanicsPlanner.CreateFreshSirocoSharedHp(Program,Before,Empty,Evidence,1,1000,Forms);
 internal (LocalRaidMechanicsPlanner Planner,LocalRaidMechanicsSnapshot Before,StageExecutionPlan Plan,LocalRaidMechanicsSnapshot After) Activate(){var f=Fresh();var plan=Kernel.Plan(Program,Before,new(Scope,0,100,Evidence,new StageActivationFact()),Deps(f.Planner));return(f.Planner,f.Mechanics,plan,f.Planner.Materialize(plan,Deps(f.Planner)));}
 // Explicit synthetic current owner state; does not claim a real C654 producer.
 internal (StageExecutionState,LocalRaidMechanicsSnapshot) Counters(StageExecutionState state,LocalRaidMechanicsSnapshot m)
 {var values=m.SirocoSharedHp!.Values.Add(227,4000).Add(228,5000).Add(229,6000);return(state with {Symbols=state.Symbols.SetItems(values)},m with {SirocoSharedHp=m.SirocoSharedHp with {Values=values}});}
}

}

// All resources/UIDs/run facts in this file are synthetic. Nine source-write
// shapes mirror the already audited ordinary contract; no actual combat proof.
internal static class SirocoSharedHpCompositeSources
{
    internal static StageSourceSpan At(int line=1)=>new("synthetic-siroco.etc",line,line+1,new('A',64));
    internal static readonly StageTimerKey SubTimer=new(StageTimerFamily.Ordinary,1,274),ResetTimer=new(StageTimerFamily.Ordinary,2,274);
    internal static StageProgram Program()
    {
        var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol S(int key,string name){var s=new StageSymbol(key,name);symbols.Add(name,s);return s;}
        var init=S(106,"2PHASE INIT");var hp=S(226,"SIROCO HP");var ordinaryHp=S(20,"PHASE0 HP");
        for(int i=0;i<3;i++){S(221+i,$"TRUECOFFIN{i+1} TYPE");S(227+i,$"TRUECOFFIN{i+1} DAMAGE");}S(224,"ORIGIN TYPE");
        var span=new StageSourceSpan(At().ResourcePath,1,10000,new('A',64));
        StageDungeonDefinition D(int id,StageSymbol symbol)=>new(new(id),null,new(symbol,10000),StageDungeonState.Open,1,null,null,null,null,At());
        var rules=ImmutableArray.CreateBuilder<StageRule>();
        void R(StageEvent? e,ImmutableArray<StagePredicate> p,params StageAction[] a)=>rules.Add(new(rules.Count,e,p,a.ToImmutableArray(),span));
        StageSetSymbol Set(StageSymbol s,int value,int line)=>new(s,StageSetOperation.AssignConstant,new StageConstantOperand(value),At(line));
        R(null,[new StageSymbolComparison(init,StageComparison.Equal,0,At())],Set(init,1,10),Set(hp,10000,20),new StageSetTimer(SubTimer,1,At(30)),new StageSetTimer(ResetTimer,2,At(40)));
        R(new StageTimerEndedEvent(SubTimer,At()),[],Enumerable.Range(0,3).Select(n=>(StageAction)new StageSubtractSymbol(hp,symbols[$"TRUECOFFIN{n+1} DAMAGE"],At(100+n*10))).ToArray());
        R(new StageSymbolChangedEvent(hp,At()),[new StageSymbolComparison(hp,StageComparison.LessOrEqual,0,At())],Set(hp,1,200));
        R(new StageTimerEndedEvent(ResetTimer,At()),[],Set(hp,10000,300));
        for(int n=0;n<3;n++)R(new StageDungeonEvent(StageDungeonEventKind.GaveUp,new(100000269+n),At()),[],Set(symbols[$"TRUECOFFIN{n+1} DAMAGE"],0,400+n*10));
        R(new StageDungeonEvent(StageDungeonEventKind.Entered,new(100000269),At()),[new StageSymbolComparison(init,StageComparison.Equal,99,At())],new StageSirocoSetBossType(At(500)));
        var phase0=new StageDefinition(0,"synthetic0",new("fixture",0),null,[D(100,ordinaryHp)],[],[],[],[],[],[],span);
        var phase1=new StageDefinition(1,"synthetic1",new("fixture",0),null,Enumerable.Range(0,3).Select(n=>D(100000269+n,hp)).ToImmutableArray(),[],[],rules.ToImmutable(),[0],[],[StageMechanic.SirocoSharedHp],span);
        return new(6,new(span.ResourcePath,new('B',64),new('C',64),span.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)},symbols.ToImmutable(),
            new(2,[1800,1200],3000,0,15,[0,0],null,12,3,1,[59,2],300,[]),
            new(null,[],Enumerable.Range(0,3).Select(n=>new StageSharedHpBinding(new(100000269+n),symbols[$"TRUECOFFIN{n+1} DAMAGE"],true,At())).ToImmutableArray(),[],[],[]),[phase0,phase1],[]);
    }
    internal static SirocoBossFormSourceBindings Forms(StageProgram p)
    {
        var archive=p.Source.Archive!;
        return SirocoBossFormSourceBindings.Freeze(p,new(archive,"synthetic.act",new('1',64)),
            Enumerable.Range(0,3).Select(n=>new SirocoBossDungeonSourceBinding(new(100000269+n),p.Symbols[$"TRUECOFFIN{n+1} TYPE"])).ToImmutableArray(),
            Enumerable.Range(0,3).Select(n=>new SirocoBossFormSourceBinding(n,100+n,[0,1],new(archive,$"synthetic{n}.mob",new('2',64)))).ToImmutableArray());
    }
}
