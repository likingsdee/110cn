using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

// All stage/source/roster/UID/stock values below are synthetic. No actual raid
// roster, real resource coverage or admission readiness is certified here.
// Materialize only simulates the documented shared character/receipt revision
// shape. It is not SQL, COMMIT, transaction rollback or owner publication proof.
internal static class RaidAdmissionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        var tests=new List<(string,Action)>();
        LocalRaidAdmissionInput Fixture(uint first=3,uint second=0,ImmutableArray<LocalRaidEntryCost>? costs=null,string domainId="synthetic-control-binding")
        {
            var owner=Guid.Parse("11111111-1111-1111-1111-111111111111");var raidId=Guid.Parse("22222222-2222-2222-2222-222222222222");
            var actor=new LocalCharacter(23,0,"ADMISSION",0,100,1,12,new(ImmutableDictionary<string,long>.Empty),98,2,100,200,5,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80},Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(12422,1)}}};
            var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
            LocalItemAsset Item(uint id,uint count,int index)=>new(Guid.Parse(index==0?"33333333-3333-3333-3333-333333333333":"44444444-4444-4444-4444-444444444444"),new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,100000,0,1,1,new('C',64)),count,0,checked((ushort)(65+index)),new(0,0),new byte[119].ToImmutableArray(),[]);
            var assets=new LocalAssetsSnapshot(owner,1,23,12,[]){Items=(first==0?ImmutableArray<LocalItemAsset>.Empty:[Item(501,first,0)]).AddRange(second==0?ImmutableArray<LocalItemAsset>.Empty:ImmutableArray.Create(Item(502,second,1)))};
            var lobby=new LocalRaidLobbyDefinition(7,76,100,12422,new(98,1,800,200,5),new(98,2,900,260,5),767,768,1,12,true,false,new('D',64)){NormalEntryCosts=costs??[new(501,1)],MaximumParties=3};
            var channel=new LocalChannelState(LocalChannelKind.Ozma,true,lobby.WaitingPoint){SelectionGeneration=9};
            var raid=new LocalRaidState(owner,1,23,9,raidId,1,7,LocalRaidMode.Normal,LocalRaidPhase.Preparing,[65],1,23,[23],lobby.SourceHash);
            var at=new StageSourceSpan("synthetic.etc",1,2,new('E',64));var symbol=new StageSymbol(1,"fixture flag");
            var action=new StageSetSymbol(symbol,StageSetOperation.AssignConstant,new StageConstantOperand(1),at);
            var rule=new StageRule(0,null,[new StageSymbolComparison(symbol,StageComparison.Equal,0,at)],[action],at);
            var hp=new StageSymbol(2,"fixture source HP");
            var dgn=new StageDungeonDefinition(new(101),null,new(hp,9999),StageDungeonState.Open,1,null,null,null,null,at);
            var stage=new StageDefinition(0,"synthetic",new("fixture.img",0),null,[dgn],[],[],[rule],[0],[],[],at);
            var source=new StageResourceIdentity("synthetic.etc",new('1',64),new('2',64),"synthetic.etc.symbol",new('3',64),new('4',64)){Archive=new(new('5',64),12345)};
            var program=new StageProgram(7,source,ImmutableDictionary<string,StageSymbol>.Empty.Add(symbol.Name,symbol).Add(hp.Name,hp),new(1,[1800,1200],null,300,3,[0,0,0,0],null,12,3,1,[98,2],300,[]),new(null,[],[],[],[],[]),[stage],[]);
            var scope=new StageExecutionScope(owner,1,raidId,7,0,1,StageRuntimeKernel.SourceIdentity(program));var initial=StageRuntimeKernel.Create(program,scope);
            var deps=new StageRuntimeDependencies(new SyntheticAdmissionDomain(domainId),null,[StageMechanic.AuthoritativeSymbolInputs]);
            var evidence=Guid.Parse("55555555-5555-5555-5555-555555555555");var utc=new DateTimeOffset(2026,11,12,0,0,0,TimeSpan.Zero);
            var image=LocalRaidInitialization.Prepare(program,scope,raid.Members,evidence,0,utc,1,123).Image;
            var plan=new StageRuntimeKernel().Plan(program,initial,new(scope,0,0,evidence,new StageActivationFact()),deps);
            // Independent synthetic admission vector: this fixture-only domain
            // is not the actual initialization producer or materializer.
            plan=plan with {After=plan.After with {Symbols=plan.After.Symbols.Add(hp.Key,image.Symbols.Single(s=>s.Symbol==hp).Value)},
                OrderedRequests=plan.OrderedRequests.Insert(0,new StageInitializedRequest(image,deps.Domain!.Identity))};
            return new(account,assets,channel,raid,lobby,program,initial,plan,deps,utc);
        }
        void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
        void Reject(Action body){try{body();}catch(InvalidDataException){return;}catch(StageRuntimeException){return;}Check.True(false,"Expected admission or stage rejection");}
        void Add(string name,Action body)=>tests.Add(("Raid admission: "+name,body));
        (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Materialize(LocalRaidAdmissionInput input,LocalRaidAdmissionPlan plan)
        {
            var selected=input.Account.Selected! with {Revision=plan.Receipt.RevisionAfter};
            var account=input.Account with {Selected=selected,Characters=[selected]};
            var key=LocalRaidAdmissionRules.Key(input.Raid.RaidId);
            return(account,plan.Assets with {Revision=selected.Revision,Receipts=plan.Assets.Receipts.SetItem(key,plan.Assets.Receipts[key] with {Revision=selected.Revision})});
        }
        Add("one ordinary debit and complete pending receipt accompany the exact prepared activation",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);Eq(2U,p.Assets.Items.Single().Count);Eq(3U,i.Assets.Items.Single().Count);Eq(LocalRaidPhase.Running,p.Raid.Phase);Eq(false,p.Replay);Eq(12L,p.Receipt.RevisionBefore);Eq(13L,p.Receipt.RevisionAfter);Eq(i.InitialPlan,p.InitialPlan);Eq(0L,p.Assets.Receipts.Single().Value.Revision);Eq(64,p.Receipt.ActivationSha256.Length);Eq(1,p.Receipt.Stocks.Length);});
        Add("OR candidates select the first sufficient actual instance and preserve others",()=>{var i=Fixture(1,3,[new(501,2),new(502,3)]);var p=LocalRaidAdmissionRules.Plan(i);Eq(1,p.Receipt.CostOrdinal);Eq(502U,p.Receipt.TicketBefore.Template.TemplateId);Eq(0U,p.Receipt.CountAfter);Eq(501U,p.Assets.Items.Single().Template.TemplateId);Eq(1U,p.Assets.Items.Single().Count);});
        Add("canonical duplicates and cargo cannot be counted as a ticket",()=>{var i=Fixture();var row=i.Assets.Items[0];Reject(()=>LocalRaidAdmissionRules.Plan(i with {Assets=i.Assets with {Items=[row,row with {InstanceId=Guid.NewGuid(),Slot=66}]}}));Reject(()=>LocalRaidAdmissionRules.Plan(i with {Assets=i.Assets with {Items=[row with {Location=1,Slot=0}]}}));Reject(()=>LocalRaidAdmissionRules.Plan(Fixture(0)));});
        Add("owner epoch selection and revision fences reject before debit",()=>{var i=Fixture();foreach(var bad in new[]{i with {Raid=i.Raid with {Owner=Guid.NewGuid()}},i with {Raid=i.Raid with {Epoch=2}},i with {Raid=i.Raid with {SelectionGeneration=10}},i with {Assets=i.Assets with {Revision=11}},i with {InitialBefore=i.InitialBefore with {Scope=i.InitialBefore.Scope with {RaidId=Guid.NewGuid()}}}})Reject(()=>LocalRaidAdmissionRules.Plan(bad));Eq(3U,i.Assets.Items[0].Count);});
        Add("normal live qualified single roster and waiting area2 are mandatory",()=>{var i=Fixture();var actor=i.Account.Selected!;foreach(var bad in new[]{i with {Raid=i.Raid with {Mode=LocalRaidMode.Guide}},i with {Raid=i.Raid with {Phase=LocalRaidPhase.Running}},i with {Raid=i.Raid with {Members=[23,24]}},i with {Channel=i.Channel with {Position=i.Lobby.RecruitingPoint}},i with {Channel=i.Channel with {Ready=false}},i with {Account=i.Account with {Selected=actor with {Level=99}}},i with {Account=i.Account with {Selected=actor with {Gameplay=actor.Gameplay with {Progression=actor.Gameplay.Progression with {Hp=0}}}}},i with {Account=i.Account with {Selected=actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty}}}}})Reject(()=>LocalRaidAdmissionRules.Plan(bad));});
        Add("empty invalid or divergent fee source rejects instead of granting free entry",()=>{var i=Fixture();foreach(var lobby in new[]{i.Lobby with {NormalEntryCosts=[]},i.Lobby with {NormalEntryCosts=[new(0,1)]},i.Lobby with {NormalEntryCosts=[new(501,0)]},i.Lobby with {NormalEntryCosts=[new(501,40000)]},i.Lobby with {SourceHash=new('F',64)}})Reject(()=>LocalRaidAdmissionRules.Plan(i with {Lobby=lobby}));});
        Add("actual coverage binding and initial source are checked without a Ready boolean",()=>{var i=Fixture();Reject(()=>LocalRaidAdmissionRules.Plan(i with {Dependencies=i.Dependencies with {Domain=null}}));Reject(()=>LocalRaidAdmissionRules.Plan(i with {Dependencies=i.Dependencies with {Domain=new SyntheticAdmissionDomain("changed")}}));Reject(()=>LocalRaidAdmissionRules.Plan(i with {Program=i.Program with {Source=i.Program.Source with {RuleEntrySha256=new('A',64)}}}));});
        Add("only a complete applicable initial phase0 plan is accepted",()=>{var i=Fixture();foreach(var plan in new[]{i.InitialPlan with {IgnoredAfterClear=true},i.InitialPlan with {After=i.InitialPlan.After with {Cleared=true}},i.InitialPlan with {After=i.InitialPlan.After with {Version=2}},i.InitialPlan with {EvidenceId=Guid.Empty},i.InitialPlan with {ProcessedEvents=0},i.InitialPlan with {Scope=i.InitialPlan.Scope with {StageIndex=1}}})Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=plan}));});
        Add("locked and any timed fee instance are explicitly unsupported",()=>{var i=Fixture();var row=i.Assets.Items[0];foreach(var attrs in new[]{row.Attributes with {Locked=true},row.Attributes with {ExpiresAt=long.MaxValue}})Reject(()=>LocalRaidAdmissionRules.Plan(i with {Assets=i.Assets with {Items=[row with {Attributes=attrs}]}}));});
        Add("pending receipt is never treated as a committed replay",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);Reject(()=>LocalRaidAdmissionRules.ReadCommitted(i.Account,p.Assets,i.Raid.RaidId,p.Receipt));Reject(()=>LocalRaidAdmissionRules.Plan(i with {Assets=p.Assets},p.Receipt));});
        Add("same committed input replays without a second debit or state publication",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var replay=LocalRaidAdmissionRules.Plan(i with {Account=saved.Account,Assets=saved.Assets,Raid=p.Raid},p.Receipt);Eq(true,replay.Replay);Eq(saved.Assets,replay.Assets);Eq(2U,replay.Assets.Items[0].Count);Eq(p.Raid,replay.Raid);});
        Add("same RaidId with changed UTC cost or activation payload rejects",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var ready=i with {Account=saved.Account,Assets=saved.Assets,Raid=p.Raid};foreach(var bad in new[]{ready with {ActivatedAtUtc=i.ActivatedAtUtc.AddSeconds(1)},ready with {Lobby=i.Lobby with {NormalEntryCosts=[new(501,2)]}},ready with {InitialPlan=i.InitialPlan with {ProcessedEvents=i.InitialPlan.ProcessedEvents+1}}})Reject(()=>LocalRaidAdmissionRules.Plan(bad,p.Receipt));Reject(()=>LocalRaidAdmissionRules.Plan(ready,p.Receipt with {CountAfter=1}));});
        Add("cold committed proof retains original owner and never automatically resumes",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var owner=Guid.NewGuid();var account=saved.Account with {OwnerGuid=owner,Epoch=2};var assets=saved.Assets with {Owner=owner,Epoch=2};var proof=LocalRaidAdmissionRules.ReadCommitted(account,assets,i.Raid.RaidId,p.Receipt);Eq(i.Account.OwnerGuid,proof.Scope.Owner);Eq(2U,assets.Items[0].Count);Eq(LocalRaidPhase.Preparing,proof.OriginRaid.Phase);});
        Add("corrupt result revision and canonical receipt data cannot prove admission",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);string key=LocalRaidAdmissionRules.Key(i.Raid.RaidId);var receipt=saved.Assets.Receipts[key];foreach(var bad in new[]{receipt with {Revision=0},receipt with {Revision=14},receipt with {Result="other"},receipt with {Input=receipt.Input+" "},receipt with {Input=JsonSerializer.Serialize(p.Receipt with {CountAfter=uint.MaxValue})}})Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(key,bad)},i.Raid.RaidId));});
        Add("UTC is explicit and cancellation or revision overflow returns no partial plan",()=>{var i=Fixture();Reject(()=>LocalRaidAdmissionRules.Plan(i with {ActivatedAtUtc=i.ActivatedAtUtc.ToOffset(TimeSpan.FromHours(8))}));using var c=new CancellationTokenSource();c.Cancel();Check.Throws<OperationCanceledException>(()=>LocalRaidAdmissionRules.Plan(i,token:c.Token));var actor=i.Account.Selected! with {Revision=long.MaxValue};Reject(()=>LocalRaidAdmissionRules.Plan(i with {Account=i.Account with {Selected=actor,Characters=[actor]},Assets=i.Assets with {Revision=long.MaxValue}}));Eq(3U,i.Assets.Items[0].Count);});
        Add("helper assembly has no SQL protocol or online owner dependency",()=>{var refs=typeof(LocalRaidAdmissionRules).Assembly.GetReferencedAssemblies().Select(a=>a.Name??"");Eq(false,refs.Any(n=>n.Contains("Infrastructure")||n.Contains("Protocol")||n.Contains("Sqlite")));});
        Add("the first quantity-sufficient alternative is frozen even when unsupported",()=>{var i=Fixture(3,3,[new(501,1),new(502,1)]);var row=i.Assets.Items[0];foreach(var attrs in new[]{row.Attributes with {Locked=true},row.Attributes with {ExpiresAt=long.MaxValue}})Reject(()=>LocalRaidAdmissionRules.Plan(i with {Assets=i.Assets with {Items=[row with {Attributes=attrs},i.Assets.Items[1]]}}));});
        Add("complete concrete request types and nested operands are frozen",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);Eq(true,p.Receipt.ActivationInput.Contains("StageStorageOnlySymbolRequest",StringComparison.Ordinal));Eq(true,p.Receipt.ActivationInput.Contains("StageConstantOperand",StringComparison.Ordinal));using var document=JsonDocument.Parse(p.Receipt.ActivationInput);var nested=document.RootElement.GetProperty("Plan").GetProperty("Actions")[0].GetProperty("Action").GetProperty("Value").GetProperty("Operand").GetProperty("Value").GetProperty("Value");Eq(1,nested.GetInt32());var saved=Materialize(i,p);var action=(StageSetSymbol)i.InitialPlan.Actions[0].Action;var changed=i.InitialPlan with {Actions=[i.InitialPlan.Actions[0] with {Action=action with {Operand=new StageConstantOperand(2)}}]};Reject(()=>LocalRaidAdmissionRules.Plan(i with {Account=saved.Account,Assets=saved.Assets,Raid=p.Raid,InitialPlan=changed},p.Receipt));});
        Add("oversized or invalid-Unicode domain payloads reject before planning a debit",()=>{var i=Fixture();foreach(string payload in new[]{new string('x',70000),"\ud800"}){var plan=i.InitialPlan with {OrderedRequests=i.InitialPlan.OrderedRequests.Add(new SyntheticAdmissionPayloadRequest(payload))};Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=plan}));}Eq(3U,i.Assets.Items[0].Count);});
        Add("source text hash and archive identity remain independent frozen fields",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);Eq(new string('1',64),p.Receipt.StageSource.RuleEntrySha256);Eq(new string('2',64),p.Receipt.StageSource.RuleTextUtf8Sha256);Eq(new string('5',64),p.Receipt.StageSource.Archive!.Sha256);Reject(()=>LocalRaidAdmissionRules.Plan(i with {Program=i.Program with {Source=i.Program.Source with {RuleTextUtf8Sha256=new('F',64)}}}));Reject(()=>LocalRaidAdmissionRules.Plan(i with {Program=i.Program with {Source=i.Program.Source with {Archive=null}}}));});
        Add("placeholder UID zero and FFFF never become an actual roster",()=>{var i=Fixture();foreach(ushort uid in new ushort[]{0,ushort.MaxValue}){var actor=i.Account.Selected! with {Id=uid};Reject(()=>LocalRaidAdmissionRules.Plan(i with {Account=i.Account with {Selected=actor,Characters=[actor]},Assets=i.Assets with {CharacterId=uid},Raid=i.Raid with {CharacterId=uid,Leader=uid,Members=[uid]}}));}});
        Add("unrelated ordinary stacks are untouched by canonical fee selection",()=>{var i=Fixture();var row=i.Assets.Items[0];var other=row with {InstanceId=Guid.NewGuid(),Template=row.Template with {TemplateId=900},Slot=66};var another=other with {InstanceId=Guid.NewGuid(),Slot=67};var p=LocalRaidAdmissionRules.Plan(i with {Assets=i.Assets with {Items=[row,other,another]}});Eq(3,p.Assets.Items.Length);Eq(true,p.Assets.Items.Any(r=>LocalItemRules.Same(r,other)));Eq(true,p.Assets.Items.Any(r=>LocalItemRules.Same(r,another)));});
        Add("incomplete or null cold receipt records reject as invalid data",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);string key=LocalRaidAdmissionRules.Key(i.Raid.RaidId);var receipt=saved.Assets.Receipts[key];foreach(string payload in new[]{"{}","null",JsonSerializer.Serialize(p.Receipt with {StageSource=null!}),JsonSerializer.Serialize(p.Receipt with {Scope=null!})})Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,saved.Assets with {Receipts=saved.Assets.Receipts.SetItem(key,receipt with {Input=payload})},i.Raid.RaidId));});
        Add("cold proof cannot move to another account sharing a local character number",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account with {Account="another-account"},saved.Assets,i.Raid.RaidId,p.Receipt));});
        // Review vectors alter only this synthetic durable receipt. Calling the same
        // private canonical writer isolates semantic validation from JSON whitespace.
        string FrozenReceipt(LocalRaidAdmissionReceipt r)
        {
            var method=typeof(LocalRaidAdmissionRules).GetMethod("Freeze",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.MakeGenericMethod(typeof(LocalRaidAdmissionReceipt));
            return (string)method.Invoke(null,[r,null])!;
        }
        string Digest(string value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
        LocalAssetsSnapshot ReplaceReceipt(LocalAssetsSnapshot assets,Guid raidId,LocalRaidAdmissionReceipt r)
        {
            string key=LocalRaidAdmissionRules.Key(raidId);return assets with {Receipts=assets.Receipts.SetItem(key,assets.Receipts[key] with {Input=FrozenReceipt(r)})};
        }
        Add("review source entry mutation cannot retain a previous intent on cold read",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var r=p.Receipt with {StageSource=p.Receipt.StageSource with {RuleEntrySha256=new('F',64)}};Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,ReplaceReceipt(saved.Assets,i.Raid.RaidId,r),i.Raid.RaidId));});
        Add("review source entry mutation cannot replay the original owner activation",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var r=p.Receipt with {StageSource=p.Receipt.StageSource with {RuleEntrySha256=new('F',64)}};Reject(()=>LocalRaidAdmissionRules.Plan(i with {Account=saved.Account,Assets=ReplaceReceipt(saved.Assets,i.Raid.RaidId,r),Raid=p.Raid},r));});
        Add("review frozen original HP cannot change while retaining its old intent",()=>{var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var r=p.Receipt with {HpBefore=99};Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,ReplaceReceipt(saved.Assets,i.Raid.RaidId,r),i.Raid.RaidId));});
        void RejectEnvelope(Func<LocalRaidAdmissionInput,LocalRaidAdmissionInput> edit)
        {
            var i=Fixture();var p=LocalRaidAdmissionRules.Plan(i);var saved=Materialize(i,p);var bad=edit(i);
            var method=typeof(LocalRaidAdmissionRules).GetMethod("Activation",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
            string activation=(string)method.Invoke(null,[bad])!;
            var r=p.Receipt with {ActivationInput=activation,ActivationSha256=Digest(activation),IntentIdentity=""};
            // Recompute the full-body digest intentionally: envelope checks must reject
            // contradictory Scope/version/After even when both digests are consistent.
            r=r with {IntentIdentity=Digest(FrozenReceipt(r))};
            Reject(()=>LocalRaidAdmissionRules.ReadCommitted(saved.Account,ReplaceReceipt(saved.Assets,i.Raid.RaidId,r),i.Raid.RaidId));
        }
        Add("review cold activation plan scope must equal the receipt scope",()=>RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {Scope=i.InitialPlan.Scope with {PhaseGeneration=2}}}));
        Add("review cold activation after scope must equal the receipt scope",()=>RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {After=i.InitialPlan.After with {Scope=i.InitialPlan.Scope with {RaidId=Guid.NewGuid()}}}}));
        Add("review cold activation expected version is initial zero",()=>RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {ExpectedVersion=2}}));
        Add("review cold activation before and after versions are zero and one",()=>{RejectEnvelope(i=>i with {InitialBefore=i.InitialBefore with {Version=1}});RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {After=i.InitialPlan.After with {Version=3}}});});
        Add("review cold activation cannot be cleared ignored or unprocessed",()=>{RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {After=i.InitialPlan.After with {Cleared=true}}});RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {IgnoredAfterClear=true}});RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {ProcessedEvents=0}});});
        Add("review cold activation after registry binding must match the receipt",()=>RejectEnvelope(i=>i with {InitialPlan=i.InitialPlan with {After=i.InitialPlan.After with {RuntimeBindingsIdentity=new('F',64)}}}));
        Add("review cold activation baseline cannot contain injected symbols",()=>RejectEnvelope(i=>i with {InitialBefore=i.InitialBefore with {Symbols=i.InitialBefore.Symbols.Add(1,9)}}));
        Add("review initialized admission requires a unique first image instead of silently becoming legacy",()=>{
            var i=Fixture();Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=i.InitialPlan with {OrderedRequests=i.InitialPlan.OrderedRequests.RemoveAt(0)}}));
            Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=i.InitialPlan with {OrderedRequests=i.InitialPlan.OrderedRequests.Add(i.InitialPlan.OrderedRequests[0])}}));
        });
        Add("review initialized after values must equal the ordered VM projection",()=>{
            var i=Fixture();Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=i.InitialPlan with {After=i.InitialPlan.After with {Symbols=i.InitialPlan.After.Symbols.SetItem(2,8888)}}}));
        });
        Add("review ordered symbol change cannot contradict its before or final value",()=>{
            var i=Fixture();int index=i.InitialPlan.OrderedRequests.Select((r,n)=>(r,n)).Single(x=>x.r is StageSymbolChangedRequest).n;
            var change=(StageSymbolChangedRequest)i.InitialPlan.OrderedRequests[index];
            Reject(()=>LocalRaidAdmissionRules.Plan(i with {InitialPlan=i.InitialPlan with {OrderedRequests=i.InitialPlan.OrderedRequests.SetItem(index,change with {Before=9})}}));
        });
        foreach(var (name,body) in tests)
            yield return(name,()=>{body();return Task.CompletedTask;});
    }
    private sealed class SyntheticAdmissionDomain(string identity) : IStageRuntimeDomainPlanner
    {
        public string Identity=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
        public bool CoversMechanic(StageMechanic mechanic)=>mechanic==StageMechanic.ScriptSymbolEffects;
        public bool CanPlan(StageAction action)=>action is StageSetSymbol {Target.Key:1};
        public bool SupportsDungeonTypeCounts=>false;
        public int DungeonTypeInCount(StageDomainPlanningContext context,string type,CancellationToken token)=>throw new InvalidOperationException("no occupancy fixture");
        public ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext context,StageAction action,CancellationToken token)
        {var delta=context.SymbolDelta??throw new Exception("fixture delta missing");return [new StageStorageOnlySymbolRequest(delta.Symbol,delta.Before,delta.After,Identity)];}
    }
    private sealed record SyntheticAdmissionPayloadRequest(string Payload):StageRuntimeDomainRequest;
}
