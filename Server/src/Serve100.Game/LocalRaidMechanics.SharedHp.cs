using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalRaidSirocoSharedHpEffect(StageExecutionScope Scope,long StageVersion,Guid EvidenceId,
    string BindingIdentity,int PrefixOrdinal,SirocoSharedHpSnapshot Before,SirocoSharedHpInput Input,SirocoSharedHpPlan Plan):StageRuntimeDomainRequest
{
    // Ephemeral immutable issuance only. Internal properties are excluded from
    // JSON and never enter snapshots/receipts/identity. They prove only that this
    // exact payload came from this calculation, not actual owner authorization.
    internal LocalRaidMechanicsPlanner? Issuer {get;init;}
    internal SirocoSharedHpSnapshot? IssuedBefore {get;init;}
    internal SirocoSharedHpInput? IssuedInput {get;init;}
    internal SirocoSharedHpPlan? IssuedPlan {get;init;}
}
public sealed record LocalRaidSirocoSharedHpPreparation(LocalRaidMechanicsSnapshot Mechanics,LocalRaidMechanicsPlanner Planner);
public sealed partial class LocalRaidMechanicsPlanner
{
    private readonly SirocoSharedHpDefinition? sharedHpDefinition;
    private readonly SirocoSharedHpPolicy? sharedHpPolicy;

    private (SirocoSharedHpDefinition?,SirocoSharedHpPolicy?) PrepareSharedHpDefinition()
    {
        if(before.SirocoSharedHp is not null&&(program.RaidType!=6||stage.Scope.StageIndex!=1||sirocoBindings is null))
            throw Invalid("Shared progress needs an explicit ordinary Siroco phase1 source and form binding.");
        // Form metadata alone is not a request to enable the separate shared
        // progress consumer. Preserve callers that only supply form bindings.
        bool declared=before.SirocoSharedHp is not null||program.RequiredMechanics.Contains(StageMechanic.SirocoSharedHp)
            ||program.Stages.Any(phase=>phase.RequiredMechanics.Contains(StageMechanic.SirocoSharedHp)
                ||phase.Rules.SelectMany(rule=>rule.OrderedActions).Any(action=>action is
                    StageSetSymbol {Target.Key:>=226 and <=229} or StageAssignSymbol {Target.Key:>=226 and <=229}
                    or StageSubtractSymbol {Target.Key:>=226 and <=229}));
        if(declared&&program.RaidType==6&&stage.Scope.StageIndex==1&&sirocoBindings is not null)
        {
            try
            {
                return (SirocoSharedHpDefinition.Freeze(program,sirocoBindings),sharedContext is null?SirocoSharedHpPolicy.LocalDelegatedV1(timestampFrequency)
                    :SirocoSharedHpPolicy.SharedNativePreparedControllerMode0V1(timestampFrequency));
            }
            catch(SirocoSharedHpException error){throw Invalid(error.Message);}
        }
        return (null,null);
    }

    // Explicit fresh phase1 calculation API. The owner must first perform its
    // actual phase lifecycle/authorization; this is not that owner or proof.
    // Never call Create from Plan: history is carried in the existing snapshot.
    public static LocalRaidSirocoSharedHpPreparation CreateFreshSirocoSharedHp(StageProgram program,StageExecutionState stage,
        LocalRaidMechanicsSnapshot before,Guid evidence,long frequency,long unix,SirocoBossFormSourceBindings forms,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(stage.Scope.RaidType!=6||stage.Scope.StageIndex!=1||before.SirocoSharedHp is not null||stage.Version!=0||stage.ClockTick!=0
            ||stage.Cleared||stage.Symbols.Count!=0||stage.Timers.Count!=0||!stage.DeferredStates.IsEmpty||stage.NextScheduleSequence!=0
            ||stage.RuntimeBindingsIdentity is not null||before.Ship is not null||before.Sanity is not null||before.PreyAreas is not null
            ||before.PreyPresence is not null||before.SirocoForms is not null
            ||!SameMap(stage.Dungeons,StageRuntimeKernel.Create(program,stage.Scope).Dungeons))
            throw Invalid("Fresh shared progress requires the exact empty phase1 KCreate baseline and no prior domain history.");
        var uninitialized=new LocalRaidMechanicsPlanner(program,stage,before,evidence,frequency,unix,forms);
        if(uninitialized.sharedHpDefinition is null||uninitialized.sharedHpPolicy is null)
            throw Invalid("Fresh shared progress requires its declared source writes or required mechanic.");
        var frame=new SirocoSharedHpFrame(stage.Scope,stage.Version,new(stage.ClockTick,unix),before.Members,stage.Symbols,stage.Dungeons);
        SirocoSharedHpSnapshot child;
        try{child=SirocoSharedHpPlanner.Create(uninitialized.sharedHpDefinition!,frame,uninitialized.sharedHpPolicy!,uninitialized.Identity,token);}
        catch(SirocoSharedHpException error){throw Invalid(error.Message);}
        var initialized=before with {SirocoSharedHp=child};
        var planner=new LocalRaidMechanicsPlanner(program,stage,initialized,evidence,frequency,unix,forms);
        if(planner.Identity!=uninitialized.Identity)throw Invalid("Shared progress initialization changed the prepared registry identity.");
        token.ThrowIfCancellationRequested();return new(initialized,planner);
    }

    private void ValidateSharedHpSnapshot(SirocoSharedHpSnapshot? child,ImmutableDictionary<int,int> symbols,long tick)
    {
        if(child is null)return;
        bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
        if(sharedHpDefinition is null||sharedHpPolicy is null||child.Scope!=stage.Scope||child.DefinitionIdentity!=sharedHpDefinition.Identity
            ||child.PolicyIdentity!=sharedHpPolicy.Identity||child.BindingIdentity!=Identity||child.Members.IsDefault||!child.Members.SequenceEqual(before.Members)
            ||child.Version<0||child.Version>sharedHpPolicy.MaximumOperations||child.Receipts is null||child.Receipts.Count!=child.Version
            ||child.Receipts.Any(p=>p.Key==Guid.Empty||p.Value is null||!Digest(p.Value.InputIdentity)||p.Value.ExpectedVersion<0||p.Value.ExpectedVersion>=child.Version)
            ||child.Receipts.Values.Select(r=>r.ExpectedVersion).Distinct().Count()!=child.Receipts.Count
            ||child.Values is null||child.Values.Keys.Any(k=>k is <226 or >229)||child.Values.Any(p=>p.Key!=226&&p.Value is <0 or >10000)
            ||!SameMap(child.Values,symbols.Where(p=>p.Key is >=226 and <=229).ToImmutableDictionary())
            ||child.Streams is null||!child.Streams.Keys.ToHashSet().SetEquals(sharedHpDefinition.Bindings.Select(b=>b.DamageSymbol.Key))
            ||child.Streams.Any(p=>p.Value is null||p.Value.ResetGeneration<0||p.Value.LastSequence<0||p.Value.LastOffset is <0 or >10000
                ||p.Value.Run is null&&(p.Value.LastSequence!=0||p.Value.LastOffset!=0)
                ||p.Value.Run is not null&&(!child.Values.TryGetValue(p.Key,out int value)||value!=p.Value.LastOffset))
            ||child.LastStageVersion<0||child.LastStageVersion>stage.Version||child.LastMoment.Tick<0||child.LastMoment.Tick>tick
            ||child.LastMoment.UnixSeconds is <0 or >int.MaxValue||child.LastMoment.UnixSeconds>unixSeconds)
            throw Invalid("Shared progress does not match the exact source/policy/registry/roster/current VM and bounded history.");
    }

    private ImmutableArray<StageRuntimeDomainRequest> SharedHp(StageDomainPlanningContext context,StageAction action,
        LocalRaidMechanicsSnapshot current,CancellationToken token)
    {
        if(sharedHpDefinition is null||sharedHpPolicy is null||current.SirocoSharedHp is not {} child)
            throw Invalid("Shared source writes require their already initialized current phase1 child snapshot.");
        var frame=new SirocoSharedHpFrame(stage.Scope,context.InputVersion,new(context.ClockTick,unixSeconds),before.Members,context.Symbols,context.Dungeons);
        var input=new SirocoSharedHpInput(stage.Scope,child.Version,Operation(context.PlannedDomainRequests.Count),evidence,Identity,frame,action,context.SymbolDelta);
        SirocoSharedHpPlan planned;
        try{planned=SirocoSharedHpPlanner.Plan(sharedHpDefinition,child,input,sharedHpPolicy,token);}
        catch(SirocoSharedHpException error){throw Invalid(error.Message);}
        return [new LocalRaidSirocoSharedHpEffect(stage.Scope,stage.Version,evidence,Identity,context.PlannedDomainRequests.Count,child,input,planned)
            {Issuer=this,IssuedBefore=child,IssuedInput=input,IssuedPlan=planned}];
    }

    private LocalRaidMechanicsSnapshot FoldSharedHp(LocalRaidMechanicsSnapshot current,LocalRaidSirocoSharedHpEffect effect,
        int ordinal,long? tick,CancellationToken token)
    {
        if(!ReferenceEquals(effect.Issuer,this)||!ReferenceEquals(effect.IssuedBefore,effect.Before)
            ||!ReferenceEquals(effect.IssuedInput,effect.Input)||!ReferenceEquals(effect.IssuedPlan,effect.Plan)
            ||sharedHpDefinition is null||sharedHpPolicy is null||current.SirocoSharedHp is not {} child||effect.Input is not {} input
            ||effect.Plan is not {} plan||effect.Scope!=stage.Scope||effect.StageVersion!=stage.Version||effect.EvidenceId!=evidence
            ||effect.BindingIdentity!=Identity||effect.PrefixOrdinal!=ordinal||!SameSharedSnapshot(effect.Before,child)
            ||input.Scope!=stage.Scope||input.ExpectedVersion!=child.Version||input.OperationId!=Operation(ordinal)||input.EvidenceId!=evidence
            ||input.RegistryIdentity!=Identity||input.Report is not null||input.Frame is not {} frame||frame.Scope!=stage.Scope
            ||frame.StageVersion!=stage.Version||frame.Moment.Tick<stage.ClockTick||tick is null||frame.Moment.Tick!=tick
            ||frame.Moment.UnixSeconds!=unixSeconds||frame.Members.IsDefault||!frame.Members.SequenceEqual(before.Members)
            ||input.Action is not {} action||!Frozen(action)||!sharedHpDefinition.CanPlan(action)
            ||plan.Replay||plan.OwnerFact is not null||plan.Effects.IsDefault||plan.Effects.Length!=1
            ||plan.Effects[0] is not {Kind:SirocoSharedHpChangeKind.ScriptWrite})
            throw Invalid("Shared progress effect lacks its exact current before/source/evidence/clock/ordinal/registry.");
        SirocoSharedHpPlan expected;
        try{expected=SirocoSharedHpPlanner.Plan(sharedHpDefinition,child,input,sharedHpPolicy,token);}
        catch(SirocoSharedHpException error){throw Invalid(error.Message);}
        if(!SameSharedPlan(expected,plan))throw Invalid("Shared progress wrapper differs from deterministic child replay.");
        return current with {SirocoSharedHp=plan.After};
    }

    private void ValidateSharedHpTrace(StageExecutionPlan plan,CancellationToken token)
    {
        if(plan.Actions.IsDefault||plan.OrderedRequests.IsDefault)throw Invalid("Missing complete shared progress action/request arrays.");
        var wrappers=plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().ToArray();
        var trace=plan.Actions.Where(a=>sharedHpDefinition?.CanPlan(a.Action)==true).ToArray();
        if(wrappers.Length!=trace.Length)throw Invalid("Shared progress effects must consume every actual source action exactly once.");
        for(int n=0;n<trace.Length;n++)
        {
            token.ThrowIfCancellationRequested();var action=trace[n];
            if(wrappers[n].Input.Action!=action.Action||action.EventOrdinal<0||action.EventOrdinal>=plan.ProcessedEvents
                ||!sharedHpDefinition!.Writes.Any(w=>w.RuleOrdinal==action.RuleOrdinal&&w.ActionOrdinal==action.ActionOrdinal&&w.Action==action.Action))
                throw Invalid("Shared progress wrapper has no matching actual ordered Kernel action trace.");
        }
    }

    // Issuance is deliberately insufficient to prove a caller's supplied frame.
    // Reconstruct the actual VM prefix at every wrapper from the original
    // Kernel requests. Domain values take effect only at their Changed/Presence
    // request, after their calculation. No domain or script is re-executed here.
    private void ValidateSharedHpFrames(StageExecutionPlan plan,CancellationToken token)
    {
        if(before.SirocoSharedHp is null&&!plan.OrderedRequests.OfType<LocalRaidSirocoSharedHpEffect>().Any())return;
        if(plan.After.Scope!=stage.Scope||stage.Version==long.MaxValue||plan.After.Version!=stage.Version+1)
            throw Invalid("Shared progress final VM scope/version differs from this exact source calculation.");
        var symbols=stage.Symbols.ToBuilder();var dungeons=stage.Dungeons.ToBuilder();bool cleared=stage.Cleared;int ordinal=0;
        void Canonical(StageSymbol symbol)
        {if(!program.Symbols.TryGetValue(symbol.Name,out var known)||known!=symbol)throw Invalid("Shared VM prefix contains a noncanonical symbol.");}
        foreach(var request in plan.OrderedRequests)
        {
            token.ThrowIfCancellationRequested();
            if(cleared&&request is StageSymbolChangedRequest or StageSymbolPresenceRecordedRequest or StageDungeonStateChangedRequest)
                throw Invalid("Shared progress VM write follows phase clear.");
            switch(request)
            {
                case StageInitializedRequest initial:
                    if(ordinal!=0)throw Invalid("Initial shared VM image is not first.");
                    foreach(var value in initial.Initialization.Symbols)
                    {Canonical(value.Symbol);if(symbols.ContainsKey(value.Symbol.Key))throw Invalid("Shared VM seed overwrites an existing value.");symbols.Add(value.Symbol.Key,value.Value);}
                    foreach(var value in initial.Initialization.Dungeons)
                    {if(!dungeons.TryGetValue(value.Dungeon,out var old)||old!=value.Before)throw Invalid("Shared VM seed differs from declared dungeon baseline.");dungeons[value.Dungeon]=value.After;}
                    break;
                case LocalRaidSirocoSharedHpEffect effect:
                    if(effect.Input?.Frame is not {} frame||frame.Symbols is null||frame.Dungeons is null
                        ||!SameMap(frame.Symbols,symbols)||!SameMap(frame.Dungeons,dungeons))
                        throw Invalid("Shared progress flat frame differs from the complete actual ordered VM prefix.");
                    break;
                case StageSymbolChangedRequest value:
                    Canonical(value.Symbol);
                    if(value.Before!=symbols.GetValueOrDefault(value.Symbol.Key)||value.Before==value.After)throw Invalid("Shared VM symbol Before/change differs from its actual ordered prefix.");
                    symbols[value.Symbol.Key]=value.After;break;
                case StageSymbolPresenceRecordedRequest value:
                    Canonical(value.Symbol);
                    if(value.Value!=0||symbols.ContainsKey(value.Symbol.Key))throw Invalid("Shared VM presence must record one actually missing explicit zero.");
                    symbols.Add(value.Symbol.Key,0);break;
                case StageDungeonStateChangedRequest value:
                    if(!dungeons.TryGetValue(value.Dungeon,out var oldState)||oldState!=value.Before||value.Before==value.After||!Enum.IsDefined(value.After))
                        throw Invalid("Shared VM dungeon Before/change differs from its actual ordered prefix.");
                    dungeons[value.Dungeon]=value.After;break;
                case StagePhaseClearedRequest:cleared=true;break;
            }
            ordinal++;
        }
        if(!SameMap(plan.After.Symbols,symbols)||!SameMap(plan.After.Dungeons,dungeons))throw Invalid("Shared progress final VM maps differ from complete ordered request projection.");
    }
    private static bool SameSharedSnapshot(SirocoSharedHpSnapshot? x,SirocoSharedHpSnapshot? y)
        =>x is not null&&y is not null&&x.Values is not null&&y.Values is not null&&x.Streams is not null&&y.Streams is not null
            &&x.Receipts is not null&&y.Receipts is not null&&!x.Members.IsDefault&&!y.Members.IsDefault
            &&x.Scope==y.Scope&&x.DefinitionIdentity==y.DefinitionIdentity&&x.PolicyIdentity==y.PolicyIdentity
            &&x.BindingIdentity==y.BindingIdentity&&x.Version==y.Version&&x.Members.SequenceEqual(y.Members)
            &&x.LastStageVersion==y.LastStageVersion&&x.LastMoment==y.LastMoment&&SameMap(x.Values,y.Values)
            &&SameMap(x.Streams,y.Streams)&&SameMap(x.Receipts,y.Receipts);
    private static bool SameSharedPlan(SirocoSharedHpPlan x,SirocoSharedHpPlan y)
        =>x.Replay==y.Replay&&x.OwnerFact==y.OwnerFact&&x.Effects.SequenceEqual(y.Effects)&&SameSharedSnapshot(x.After,y.After);
}
