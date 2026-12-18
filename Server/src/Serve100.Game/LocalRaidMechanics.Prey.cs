using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalRaidPreyAreaEffect(StageExecutionScope Scope,long StageVersion,Guid EvidenceId,string BindingIdentity,
    int PrefixOrdinal,PreyAreaSpawnSnapshot Before,PreyAreaPresence Presence,PreyAreaSpawnInput Input,PreyAreaSpawnPlan Plan):StageRuntimeDomainRequest
{
    // The existing admission StageAction converter preserves concrete arguments.
    // Do not rely on polymorphic serialization of Input.Command's base type.
    public StageAction SourceAction=>Input.Command switch
    {
        PreyAreaReserve a=>a.Action,PreyAreaSpawn a=>a.Action,PreyAreaProjectionWrite a=>a.Action,
        _=>throw new InvalidDataException("Unsupported source action in Prey effect.")
    };
}
public sealed partial class LocalRaidMechanicsPlanner
{
    private readonly PreyAreaSpawnDefinition? preyAreaDefinition;
    private readonly PreyAreaSpawnPolicy? preyAreaPolicy;

    private ImmutableArray<StageRuntimeDomainRequest> Prey(StageDomainPlanningContext context,StageAction action,
        LocalRaidMechanicsSnapshot current,CancellationToken token)
    {
        if(preyAreaDefinition is null||preyAreaPolicy is null||current.PreyAreas is not {} areas||current.PreyPresence is not {} presence)
            throw Invalid("Prey source actions need prepared areas and an explicit current presence witness.");
        if(action is StageSetSymbol {Target.Key:>=317 and <=320} fixedSet)
        {
            if(context.SymbolDelta is not {} delta||delta.Symbol!=fixedSet.Target||delta.Before!=context.Symbols.GetValueOrDefault(delta.Symbol.Key))
                throw Invalid("Fixed source placement needs its exact current VM delta.");
            var storage=new StageStorageOnlySymbolRequest(delta.Symbol,delta.Before,delta.After,Identity);
            ValidateFixedPreyStorage(current,storage);return [storage];
        }
        PreyAreaSpawnCommand command=action switch
        {
            StagePreyReserveSpawn a=>new PreyAreaReserve(a),StagePreySpawn a=>new PreyAreaSpawn(a),
            StageSetSymbol a=>new PreyAreaProjectionWrite(a),_=>throw Invalid("Unsupported declared Prey action.")
        };
        // The actual prefix has already been folded. Never store the old prefix
        // recursively inside each effect/receipt; its real ordinal binds order.
        var coreContext=context with {PlannedDomainRequests=ImmutableList<StageRuntimeDomainRequest>.Empty};
        var input=new PreyAreaSpawnInput(stage.Scope,areas.Version,Operation(context.PlannedDomainRequests.Count),areas.OwnerSeed,
            coreContext,presence,new(context.ClockTick,unixSeconds),command);
        PreyAreaSpawnPlan planned;
        try{planned=PreyAreaSpawnPlanner.Plan(preyAreaDefinition,areas,input,preyAreaPolicy,token);}
        catch(PreyAreaSpawnException error){throw Invalid(error.Message);}
        var values=PreyValues(coreContext,planned);
        return values.Insert(0,new LocalRaidPreyAreaEffect(stage.Scope,stage.Version,evidence,Identity,
            context.PlannedDomainRequests.Count,areas,presence,input,planned));
    }

    private ImmutableArray<StageRuntimeDomainRequest> PreyValues(StageDomainPlanningContext context,PreyAreaSpawnPlan plan)
    {
        var values=ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();var keys=new HashSet<int>();var ids=new HashSet<StageDungeonId>();
        StageSymbol Canonical(StageSymbol s)=>program.Symbols.TryGetValue(s.Name,out var known)&&known==s?s:throw Invalid("Prey calculated symbol is not canonical.");
        void Symbol(StageSymbol s,int beforeValue,int afterValue)
        {
            _=Canonical(s);
            if(beforeValue!=context.Symbols.GetValueOrDefault(s.Key)||!keys.Add(s.Key))throw Invalid("Prey HP/symbol values do not match their unique current VM before.");
            if(context.SymbolDelta?.Symbol==s)return;
            if(beforeValue!=afterValue)values.Add(new StageDomainSymbolValueRequest(s,beforeValue,afterValue,Identity));
        }
        foreach(var value in plan.Symbols)Symbol(value.Symbol,value.Before,value.After);
        foreach(var value in plan.Dungeons)
        {
            var source=preyAreaDefinition!.Dungeons[stage.Scope.StageIndex].SingleOrDefault(d=>d.Id==value.Dungeon);
            if(source is null||source.HpSymbol!=value.HpSymbol||!ids.Add(value.Dungeon)||!context.Dungeons.TryGetValue(value.Dungeon,out var beforeState)
                ||beforeState!=value.StateBefore||!Enum.IsDefined(value.StateAfter))throw Invalid("Prey dungeon effect lacks its exact source/current state.");
            Symbol(value.HpSymbol,value.HpBefore,value.HpAfter);
            if(value.StateBefore!=value.StateAfter)values.Add(new StageDomainDungeonStateValueRequest(value.Dungeon,value.StateBefore,value.StateAfter,Identity));
        }
        return values.ToImmutable();
    }

    private void ValidateFixedPreyStorage(LocalRaidMechanicsSnapshot current,StageStorageOnlySymbolRequest value)
    {
        if(stage.Scope.StageIndex!=1||preyAreaDefinition is null||current.PreyAreas is not {} areas||current.PreyPresence is null
            ||value.BindingIdentity!=Identity||!program.Symbols.TryGetValue(value.Symbol.Name,out var known)||known!=value.Symbol
            ||!preyAreaDefinition.Phase2Areas.TryGetValue(value.Symbol.Key,out int expected)||value.Before!=expected||value.After!=expected
            ||!areas.Areas.TryGetValue(value.Symbol.Key,out var slot)||slot.Dungeon!=expected)
            throw Invalid("Only already seeded exact phase2 source placement can be classified as storage.");
    }

    private LocalRaidMechanicsSnapshot FoldPrey(LocalRaidMechanicsSnapshot current,LocalRaidPreyAreaEffect effect,
        int ordinal,bool replay,CancellationToken token)
    {
        var input=effect.Input;var after=effect.Plan.After;
        if(preyAreaDefinition is null||preyAreaPolicy is null||current.PreyAreas is not {} beforeAreas||current.PreyPresence is not {} presence
            ||effect.Scope!=stage.Scope||effect.StageVersion!=stage.Version||effect.EvidenceId!=evidence||effect.BindingIdentity!=Identity
            ||effect.PrefixOrdinal!=ordinal||effect.Before!=beforeAreas||effect.Presence!=presence||effect.Plan.Replay||effect.Plan.Outcome is not null
            ||input.Scope!=stage.Scope||input.ExpectedVersion!=beforeAreas.Version||input.OwnerSeed!=beforeAreas.OwnerSeed||input.OperationId!=Operation(ordinal)
            ||input.Context.Scope!=stage.Scope||input.Context.InputVersion!=stage.Version||input.Context.ClockTick<stage.ClockTick
            ||!input.Context.PlannedDomainRequests.IsEmpty||input.Presence!=presence||input.Moment.Tick!=input.Context.ClockTick||input.Moment.UnixSeconds!=unixSeconds
            ||after.Scope!=stage.Scope||after.Version!=checked(beforeAreas.Version+1)||after.DefinitionIdentity!=preyAreaDefinition.Identity||after.PolicyIdentity!=preyAreaPolicy.Identity
            ||after.OwnerSeed!=beforeAreas.OwnerSeed||!after.Members.SequenceEqual(before.Members)||after.LastStageVersion!=stage.Version
            ||after.LastTick!=input.Context.ClockTick||after.LastUnixSeconds!=unixSeconds||after.LastPresenceVersion!=presence.Version
            ||after.LastPresenceIdentity!=PreyAreaSpawnEngine.PresenceIdentity(presence))
            throw Invalid("Prey effect does not follow this exact immutable before/source/presence/evidence/prefix.");
        StageAction source=input.Command switch {PreyAreaReserve a=>a.Action,PreyAreaSpawn a=>a.Action,PreyAreaProjectionWrite a=>a.Action,_=>throw Invalid("No actual owner lifecycle command is admitted by this source adapter.")};
        if(!Frozen(source)||!preyAreaDefinition.CanPlan(source))throw Invalid("Foreign Prey source action.");
        if(replay)
        {
            PreyAreaSpawnPlan expected;
            try{expected=PreyAreaSpawnPlanner.Plan(preyAreaDefinition,beforeAreas,input,preyAreaPolicy,token);}
            catch(PreyAreaSpawnException error){throw Invalid(error.Message);}
            if(!SameAreaPlan(expected,effect.Plan))throw Invalid("Prey effect differs from one deterministic materialization replay.");
        }
        return current with {PreyAreas=after};
    }
    private static bool SameMap<TKey,TValue>(IReadOnlyDictionary<TKey,TValue> a,IReadOnlyDictionary<TKey,TValue> b) where TKey:notnull
        =>a.Count==b.Count&&a.All(p=>b.TryGetValue(p.Key,out var value)&&EqualityComparer<TValue>.Default.Equals(p.Value,value));
    private static bool SameAreaPlan(PreyAreaSpawnPlan a,PreyAreaSpawnPlan b)
    {
        var x=a.After;var y=b.After;
        return a.Replay==b.Replay&&a.Outcome==b.Outcome&&a.Symbols.SequenceEqual(b.Symbols)&&a.Dungeons.SequenceEqual(b.Dungeons)&&a.Areas.SequenceEqual(b.Areas)
            &&x.Scope==y.Scope&&x.Version==y.Version&&x.DefinitionIdentity==y.DefinitionIdentity&&x.PolicyIdentity==y.PolicyIdentity
            &&x.OwnerSeed==y.OwnerSeed&&x.DrawCounter==y.DrawCounter&&x.Members.SequenceEqual(y.Members)
            &&x.LastTick==y.LastTick&&x.LastUnixSeconds==y.LastUnixSeconds&&x.LastStageVersion==y.LastStageVersion
            &&x.LastPresenceVersion==y.LastPresenceVersion&&x.LastPresenceIdentity==y.LastPresenceIdentity
            &&SameMap(x.Areas,y.Areas)&&SameMap(x.Reservations,y.Reservations)&&SameMap(x.Receipts,y.Receipts);
    }
}
