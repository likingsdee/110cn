using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using System.Buffers.Binary;

namespace Serve100.Game;
public sealed class StageRuntimeKernel
{
    private static StageRuntimeException Fail(string code,string message)=>new(code,message);
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string SourceIdentity(StageProgram program)=>Hash((program.Mode==LocalRaidMode.Normal?"":"mode:"+(int)program.Mode+"\n")+string.Join('\n',new[]{program.RaidType.ToString(CultureInfo.InvariantCulture),program.Source.RulePath,
        program.Source.RuleEntrySha256,program.Source.RuleTextUtf8Sha256,program.Source.SymbolPath,program.Source.SymbolEntrySha256,
        program.Source.SymbolTextUtf8Sha256,program.Source.Archive?.Sha256??"",program.Source.Archive?.Bytes.ToString(CultureInfo.InvariantCulture)??""}
        .Concat(program.Stages.Select(s=>$"{s.WireIndex}:{s.Source.NormalizedLfUtf8Sha256}"))));
    public static StageExecutionState Create(StageProgram program,StageExecutionScope scope)
    {
        ValidateScope(program,scope);
        var stage=program.Stages.Single(s=>s.WireIndex==scope.StageIndex);
        if(stage.Dungeons.Any(d=>d.Id.Value<=0||!Enum.IsDefined(d.InitialState))||stage.Dungeons.Select(d=>d.Id).Distinct().Count()!=stage.Dungeons.Length)
            throw Fail("InvalidProgram","Invalid or duplicate stage dungeon identity/state.");
        return new(scope,0,0,false,ImmutableDictionary<int,int>.Empty,stage.Dungeons.ToImmutableDictionary(d=>d.Id,d=>d.InitialState),
            ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty,[],0);
    }
    private static void ValidateScope(StageProgram program,StageExecutionScope scope)
    {
        if(scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0||scope.RaidType!=program.RaidType
            ||scope.StageIndex>1||program.Stages.Count(s=>s.WireIndex==scope.StageIndex)!=1)
            throw Fail("InvalidScope","Stage scope has no current owner/raid/phase identity.");
        if(scope.SourceIdentity!=SourceIdentity(program))throw Fail("SourceMismatch","Snapshot source identity differs from the prepared program.");
    }
    private static string DependenciesIdentity(StageRuntimeDependencies deps)
    {
        // Presence and length boundaries are part of the hash input. In
        // particular, embedded newlines and the literal "<none>" cannot rebind
        // a snapshot to a different combination of registry identities.
        var fields=new List<string>{deps.Domain is null?"0":"1",deps.Domain?.Identity??"",
            deps.ClockUnits is null?"0":"1",deps.ClockUnits?.Identity??""};
        fields.AddRange(deps.AuthoritativeInputs.Order().Select(v=>((int)v).ToString(CultureInfo.InvariantCulture)));
        var encoding=new UTF8Encoding(encoderShouldEmitUTF8Identifier:false,throwOnInvalidBytes:true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);Span<byte> length=stackalloc byte[4];
        try
        {
            foreach(string field in fields)
            {
                byte[] value=encoding.GetBytes(field);BinaryPrimitives.WriteInt32LittleEndian(length,value.Length);
                hash.AppendData(length);hash.AppendData(value);
            }
        }
        catch(EncoderFallbackException){throw Fail("InvalidRegistryIdentity","Registry identities require well-formed Unicode and strict UTF-8 encoding.");}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public static StageRuntimePreflight Preflight(StageProgram program,StageRuntimeDependencies dependencies)
    {
        var missing=new HashSet<string>(StringComparer.Ordinal);
        var mechanics=program.RequiredMechanics.ToBuilder();
        if(dependencies.ClockUnits is {} clockUnits&&!clockUnits.AppliesTo(program))
            missing.Add("Clock units source binding");
        if(program.Symbols.Any(p=>p.Key!=p.Value.Name||p.Value.Key<0)||program.Symbols.Values.Select(s=>s.Key).Distinct().Count()!=program.Symbols.Count)
            missing.Add("Ambiguous symbol identity");
        foreach(var stage in program.Stages)
        {
            mechanics.UnionWith(stage.RequiredMechanics);
            var ids=stage.Dungeons.Select(d=>d.Id).Concat(stage.Areas.Where(a=>a.DungeonId>0).Select(a=>new StageDungeonId(a.DungeonId))).ToHashSet();
            void Symbol(StageSymbol s) {if(!program.Symbols.TryGetValue(s.Name,out var known)||known!=s)missing.Add("Unknown symbol "+s.Name);}
            void Dungeon(StageDungeonId id) {if(!ids.Contains(id))missing.Add("Unknown stage dungeon "+id.Value);}
            for(int ordinal=0;ordinal<stage.Rules.Length;ordinal++)
            {
                var rule=stage.Rules[ordinal];if(rule.Ordinal!=ordinal)missing.Add("Non-contiguous rule ordinals");
                switch(rule.EventFilter)
                {
                    case StageSymbolChangedEvent e:Symbol(e.Symbol);mechanics.Add(StageMechanic.AuthoritativeSymbolInputs);break;
                    case StageDungeonEvent e:Dungeon(e.Dungeon);mechanics.Add(StageMechanic.AuthoritativeDungeonEvents);break;
                    case StageBossKilledEvent e:if(e.Monster is 0 or uint.MaxValue)missing.Add("Invalid boss template");mechanics.Add(StageMechanic.AuthoritativeDungeonEvents);break;
                    case StageMapEnteredEvent:mechanics.Add(StageMechanic.AuthoritativeDungeonEvents);break;
                    case StageTimerEndedEvent:break;
                    case StageAreaEvent:mechanics.Add(StageMechanic.AuthoritativeDungeonEvents);break;
                    case null:break;
                    default:missing.Add("Unknown event filter");break;
                }
                foreach(var predicate in rule.AllPredicates)
                    switch(predicate)
                    {
                        case StageSymbolComparison p:Symbol(p.Symbol);mechanics.Add(StageMechanic.AuthoritativeSymbolInputs);if(!Enum.IsDefined(p.Comparison))missing.Add("Unknown comparison");break;
                        case StageDungeonStateEquals p:Dungeon(p.Dungeon);if(!Enum.IsDefined(p.State))missing.Add("Unknown state");break;
                        case StageDungeonTypeInCountEquals:
                            if(dependencies.Domain?.SupportsDungeonTypeCounts!=true)missing.Add("Actual party occupancy planner");break;
                        case StageAreaStateEquals:
                        case StagePhaseEndCondition:break;
                        default:missing.Add("Unknown predicate");break;
                    }
                for(int i=0;i<rule.OrderedActions.Length;i++)
                {
                    var action=rule.OrderedActions[i];bool domain=false;
                    switch(action)
                    {
                        case StageSetSymbol a:
                            Symbol(a.Target);if(a.Operand is StageSymbolOperand o)Symbol(o.Symbol);else if(a.Operand is not StageConstantOperand)missing.Add("Unknown operand");
                            if(!Enum.IsDefined(a.Operation)||(a.Operation==StageSetOperation.AssignConstant&&a.Operand is not StageConstantOperand))missing.Add("Unknown SET operation");
                            mechanics.Add(StageMechanic.ScriptSymbolEffects);domain=true;break;
                        case StageAssignSymbol a:Symbol(a.Target);Symbol(a.SourceSymbol);mechanics.Add(StageMechanic.ScriptSymbolEffects);domain=true;break;
                        case StageSubtractSymbol a:Symbol(a.Target);Symbol(a.SourceSymbol);mechanics.Add(StageMechanic.ScriptSymbolEffects);domain=true;break;
                        case StageSetDungeonState a:Dungeon(a.Dungeon);if(!Enum.IsDefined(a.State))missing.Add("Unknown state");break;
                        case StageReserveDungeonState a:
                            Dungeon(a.Dungeon);if(!Enum.IsDefined(a.State)||a.DelayRaw<0)missing.Add("Invalid deferred state");
                            if(dependencies.ClockUnits?.SupportsDeferredState!=true)missing.Add("Deferred-state unit adapter");break;
                        case StageSetTimer a:
                            if(a.DurationRaw<0||!Enum.IsDefined(a.Key.Family))missing.Add("Invalid timer");
                            if(dependencies.ClockUnits?.SupportsTimer(a.Key.Family)!=true)missing.Add("Timer unit adapter "+a.Key.Family);break;
                        case StageResetTimer a:if(!Enum.IsDefined(a.Key.Family))missing.Add("Unknown timer family");break;
                        case StageClearPhase:
                            if(i!=rule.OrderedActions.Length-1
                                && !(program.RaidType==7&&program.Mode==LocalRaidMode.Guide&&rule.OrderedActions.Skip(i+1).All(tail=>tail is StageResetTimer))
                                && !(program.RaidType is 1 or 2&&rule.OrderedActions.Skip(i+1).All(tail=>tail is StageResetTimer or StageSetDungeonState or StageSetSymbol)))
                                missing.Add("CLEAR PHASE must be final except for approved cleanup tails");break;
                        case StageKickDungeon a:Dungeon(a.Dungeon);if(!Enum.IsDefined(a.Policy))missing.Add("Unknown kick policy");domain=true;break;
                        default:
                            if(SpecialMechanic(action) is {} mechanic){mechanics.Add(mechanic);domain=true;}
                            else missing.Add("Unknown action "+action.GetType().Name);break;
                    }
                    if(domain&&dependencies.Domain?.CanPlan(action)!=true)missing.Add("Domain action binding "+action.GetType().Name);
                }
            }
        }
        foreach(var mechanic in mechanics)
            if(!Enum.IsDefined(mechanic))missing.Add("Unknown mechanic");
            else
            if(mechanic is StageMechanic.AuthoritativeDungeonEvents or StageMechanic.AuthoritativeSymbolInputs)
            {if(!dependencies.AuthoritativeInputs.Contains(mechanic))missing.Add("Owner authority "+mechanic);}
            else if(dependencies.Domain?.CoversMechanic(mechanic)!=true)missing.Add("Mechanic "+mechanic);
        if(dependencies.Domain is {} domainPlanner&&string.IsNullOrWhiteSpace(domainPlanner.Identity))missing.Add("Domain registry identity");
        if(dependencies.ClockUnits is {} clock&&string.IsNullOrWhiteSpace(clock.Identity))missing.Add("Clock-unit identity");
        try{_=DependenciesIdentity(dependencies);}catch(StageRuntimeException error)when(error.Code=="InvalidRegistryIdentity")
        {missing.Add("Registry identities require strict UTF-8 encoding");}
        return new(missing.Order(StringComparer.Ordinal).ToImmutableArray());
    }
    private static StageMechanic? SpecialMechanic(StageAction action)=>action switch
    {
        StageSubtractMax=>StageMechanic.OzmaSubtractMax,StagePreyReserveSpawn or StagePreySpawn=>StageMechanic.PreySpawn,
        StagePreySlenikon=>StageMechanic.PreySlenikon,StageSirocoSetBossType or StageSirocoChangeBossType=>StageMechanic.SirocoBossType,
        StageOzmaSanityRecoveryAlways or StageOzmaInitSanity or StageOzmaSetSanityMax or StageOzmaSanityRecovery or StageOzmaSanityFullRecovery=>StageMechanic.OzmaSanity,
        StageOzmaEmblemAdventRandomParty or StageOzmaPatternCounterStartTime or StageOzmaLastPatternStart=>StageMechanic.OzmaPatterns,
        StageAntonOpenRandomHatchery=>StageMechanic.AntonMechanics,
        StageLukeFailPhase or StageLukePhaseEnd or StageLukeResetSanctumObject=>StageMechanic.LukeMechanics,
        StageFiendwarCreateEnemy or StageFiendwarCreateMonsters or StageFiendwarCreateMerchant or StageFiendwarDeleteAllEnemy
            or StageFiendwarDeleteMonster or StageFiendwarMoveEnemy or StageFiendwarWarningEnemy or StageFiendwarFail
            or StageFiendwarBossPatternInit or StageFiendwarSingleCreateEnemy or StageFiendwarSingleCreateMonster=>StageMechanic.FiendwarMechanics,
        _=>null
    };
    public StageExecutionPlan Plan(StageProgram program,StageExecutionState before,StageExecutionInput input,
        StageRuntimeDependencies dependencies,StageRuntimeLimits? limits=null,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(input.Scope!=before.Scope)throw Fail("ScopeMismatch","Owner fact is bound to another immutable scope.");
        if(input.ExpectedVersion!=before.Version)throw Fail("VersionMismatch","Owner fact was proved against another snapshot version.");
        ValidateScope(program,before.Scope);
        if(before.Version<0||before.ClockTick<0||input.EvidenceId==Guid.Empty)throw Fail("InvalidInput","Missing fact evidence or invalid snapshot version/clock.");
        if(input.ClockTick<before.ClockTick)throw Fail("ClockRegression","Observed clock moved backwards.");
        if(before.RuntimeBindingsIdentity is {} identity&&identity!=DependenciesIdentity(dependencies))
            throw Fail("DependenciesChanged","Snapshot belongs to another unit/domain/authority registry generation.");
        var preflight=Preflight(program,dependencies);if(!preflight.Ready)throw Fail("Preflight",string.Join("; ",preflight.Missing));
        var bound=limits??new();
        if(bound.MaximumEvents<=0||bound.MaximumActions<=0||bound.MaximumRequests<=0||bound.MaximumTimers<0||bound.MaximumDeferredStates<0)
            throw Fail("InvalidLimits","Per-plan capacities must be finite positive work limits and nonnegative schedule limits.");
        if(before.Cleared)return new(before.Scope,before.Version,input.EvidenceId,DependenciesIdentity(dependencies),before,[],[],0,true);
        return new Calculation(program,before,input,dependencies,bound,cancellationToken).Run();
    }
    public static void EnsureApplicable(StageExecutionPlan plan,StageExecutionState current,StageRuntimeDependencies dependencies)
    {
        if(plan.Scope!=current.Scope||plan.ExpectedVersion!=current.Version)throw Fail("StalePlan","Plan no longer belongs to the current owner snapshot.");
        if(plan.DependenciesIdentity!=DependenciesIdentity(dependencies))throw Fail("DependenciesChanged","Domain/unit registry changed after planning.");
    }
    private sealed class Calculation
    {
        private readonly StageProgram program;private readonly StageExecutionState before;private readonly StageExecutionInput input;
        private readonly StageRuntimeDependencies deps;private readonly StageRuntimeLimits limits;private readonly CancellationToken token;
        private readonly StageDefinition stage;private readonly ImmutableDictionary<int,int>.Builder symbols;
        private readonly ImmutableDictionary<StageDungeonId,StageDungeonState>.Builder dungeons;
        private readonly ImmutableDictionary<StageTimerKey,StagePendingTimer>.Builder timers;
        private readonly List<StagePendingDungeonState> deferred;private long sequence;private bool cleared;
        private readonly Queue<Wake> queue=new();private readonly ImmutableArray<StageRuntimeRequest>.Builder requests=ImmutableArray.CreateBuilder<StageRuntimeRequest>();
        private readonly ImmutableArray<StageActionExecution>.Builder actions=ImmutableArray.CreateBuilder<StageActionExecution>();
        private int processed;
        private StageEvent? currentEvent;
        private ImmutableList<StageRuntimeDomainRequest> domainRequests=ImmutableList<StageRuntimeDomainRequest>.Empty;
        private sealed record Wake(StageEvent? Event=null,StagePendingTimer? Timer=null,StagePendingDungeonState? Deferred=null);
        internal Calculation(StageProgram program,StageExecutionState before,StageExecutionInput input,StageRuntimeDependencies deps,StageRuntimeLimits limits,CancellationToken token)
        {
            this.program=program;this.before=before;this.input=input;this.deps=deps;this.limits=limits;this.token=token;
            stage=program.Stages.Single(s=>s.WireIndex==before.Scope.StageIndex);symbols=before.Symbols.ToBuilder();dungeons=before.Dungeons.ToBuilder();timers=before.Timers.ToBuilder();
            deferred=before.DeferredStates.ToList();sequence=before.NextScheduleSequence;
            if(symbols.Keys.Any(k=>!program.Symbols.Values.Any(s=>s.Key==k))||dungeons.Count!=stage.Dungeons.Length||stage.Dungeons.Any(d=>!dungeons.ContainsKey(d.Id))
                ||dungeons.Values.Any(s=>!Enum.IsDefined(s))||sequence<0||timers.Count>limits.MaximumTimers||deferred.Count>limits.MaximumDeferredStates
                ||timers.Any(p=>p.Key!=p.Value.Key||p.Value.Sequence<=0||p.Value.Sequence>sequence||p.Value.RawDuration<0||p.Value.DueTick<0||!Enum.IsDefined(p.Key.Family))
                ||deferred.Any(p=>!dungeons.ContainsKey(p.Dungeon)||!Enum.IsDefined(p.State)||p.RawDelay<0||p.DueTick<0||p.Sequence<=0||p.Sequence>sequence)
                ||(timers.Count+deferred.Count>0&&before.RuntimeBindingsIdentity is null)
                ||timers.Values.Select(t=>t.Sequence).Concat(deferred.Select(d=>d.Sequence)).Distinct().Count()!=timers.Count+deferred.Count)
                throw Fail("InvalidSnapshot","Snapshot contains unknown identities, schedule corruption or capacity overflow.");
        }
        private void Enqueue(Wake wake)
        {if(queue.Count>=limits.MaximumEvents)throw Fail("EventLimit","Derived FIFO capacity exceeded.");queue.Enqueue(wake);}
        private void Request(StageRuntimeRequest request)
        {
            if(requests.Count>=limits.MaximumRequests)throw Fail("RequestLimit","Ordered request capacity exceeded.");
            requests.Add(request);
            if(request is StageRuntimeDomainRequest domain)domainRequests=domainRequests.Add(domain);
        }
        private StageSymbol Canonical(StageSymbol symbol)=>program.Symbols.TryGetValue(symbol.Name,out var known)&&known==symbol?symbol:throw Fail("UnknownSymbol","Owner fact references an unknown symbol.");
        private StageDungeonId Dungeon(StageDungeonId id)=>dungeons.ContainsKey(id)?id:throw Fail("UnknownDungeon","Owner fact references an undeclared stage dungeon.");
        private int Read(StageSymbol symbol)=>symbols.GetValueOrDefault(Canonical(symbol).Key);
        private StageSourceSpan Source=>stage.Source;
        private void SymbolChanged(StageSymbol symbol,int next,bool reemitSameValue=false)
        {
            int old=Read(symbol);bool present=symbols.ContainsKey(symbol.Key);symbols[symbol.Key]=next;
            if(old==next)
            {
                if(!present)Request(new StageSymbolPresenceRecordedRequest(symbol,next));
                if(reemitSameValue)Enqueue(new(new StageSymbolChangedEvent(symbol,Source)));
                return;
            }
            Request(new StageSymbolChangedRequest(symbol,old,next));
            Enqueue(new(new StageSymbolChangedEvent(symbol,Source)));
        }
        private StageDungeonEvent? StateChanged(StageDungeonId id,StageDungeonState next,bool enqueue=true)
        {
            Dungeon(id);if(!Enum.IsDefined(next))throw Fail("InvalidState","Unknown dungeon state.");var old=dungeons[id];if(old==next)return null;
            dungeons[id]=next;Request(new StageDungeonStateChangedRequest(id,old,next));
            if(program.RaidType is 0 or 1&&old!=StageDungeonState.Open&&next==StageDungeonState.Open
                &&stage.Dungeons.SingleOrDefault(d=>d.Id==id)?.HpBinding is {} hp&&Read(hp.Symbol)!=hp.InitialValueRaw)
                SymbolChanged(hp.Symbol,hp.InitialValueRaw);
            if(program.RaidType==7&&old!=StageDungeonState.Open&&next==StageDungeonState.Open
                &&stage.Dungeons.SingleOrDefault(d=>d.Id==id)?.HpBinding is {} ozmaHp&&Read(ozmaHp.Symbol)!=0)
                SymbolChanged(ozmaHp.Symbol,0);
            var changed=new StageDungeonEvent(StageDungeonEventKind.StateChanged,id,Source);
            if(enqueue)Enqueue(new(changed));return changed;
        }
        private StageDomainPlanningContext Context(StageSymbolDelta? delta=null)=>new(before.Scope,before.Version,input.ClockTick,symbols.ToImmutable(),dungeons.ToImmutable(),delta){PlannedDomainRequests=domainRequests};
        private void Domain(StageAction action,StageSymbolDelta? delta=null)
        {
            token.ThrowIfCancellationRequested();var planned=deps.Domain!.Plan(Context(delta),action,token);token.ThrowIfCancellationRequested();
            if(planned.IsDefaultOrEmpty)throw Fail("EmptyDomainPlan","Registered action did not produce a materialized typed domain request.");
            foreach(var request in planned)
            {
                token.ThrowIfCancellationRequested();
                if(request is null)throw Fail("EmptyDomainPlan","Domain planner returned a null effect.");
                if(request is StageStorageOnlySymbolRequest storage&&(delta is null||storage.Symbol!=delta.Symbol||storage.Before!=delta.Before||storage.After!=delta.After||string.IsNullOrWhiteSpace(storage.BindingIdentity)))
                    throw Fail("InvalidDomainPlan","Storage-only binding does not match this symbol delta.");
                if(request is StageDomainSymbolValueRequest value)
                {
                    var symbol=Canonical(value.Symbol);
                    if(value.BindingIdentity!=deps.Domain.Identity||value.Before!=Read(symbol)||delta?.Symbol==symbol)
                        throw Fail("InvalidDomainPlan","Calculated domain value lacks its exact binding/current value or overwrites the active script target.");
                    Request(value);SymbolChanged(symbol,value.After);
                }
                else if(request is StageDomainDungeonStateValueRequest state)
                {
                    var dungeon=Dungeon(state.Dungeon);
                    if(state.BindingIdentity!=deps.Domain.Identity||state.Before!=dungeons[dungeon]||!Enum.IsDefined(state.After))
                        throw Fail("InvalidDomainPlan","Calculated dungeon state lacks its exact binding/current source state.");
                    Request(state);StateChanged(dungeon,state.After);
                }
                else
                {
                    if(request is IStageFiendwarDomainEffect fw)
                    {
                        foreach(var k in fw.DroppedTimers)if(timers.Remove(k))Request(new StageTimerResetRequest(k));
                        foreach(int area in fw.ChangedAreas)Enqueue(new(new StageAreaEvent(StageAreaEventKind.StateChanged,area,Source)));
                    }
                    Request(request);
                }
            }
        }
        private void Write(StageAction action,StageSymbol symbol,int value,bool reemitSameValue=false)
        {
            int old=Read(symbol);
            Domain(action,new(symbol,old,value));SymbolChanged(symbol,value,reemitSameValue);
        }
        private void RequireAuthority(StageMechanic authority)
        {if(!deps.AuthoritativeInputs.Contains(authority))throw Fail("AuthorityMissing","Owner fact authority has no registered verified source.");}
        private void Initialize(LocalRaidInitializationSeed seed)
        {
            seed.Validate(program,before,input,deps,token);
            Request(new StageInitializedRequest(seed.Image,seed.DomainIdentity));
            // Explicit local initialization policy: populate the entire image
            // without change events, then evaluate ordinary initial rules.
            foreach(var value in seed.Image.Symbols)
            {
                token.ThrowIfCancellationRequested();var symbol=Canonical(value.Symbol);
                if(symbols.ContainsKey(symbol.Key))throw Fail("InvalidInitialization","Initial VM is no longer the empty baseline.");
                symbols.Add(symbol.Key,value.Value);
            }
            foreach(var state in seed.Image.Dungeons)
            {
                token.ThrowIfCancellationRequested();var dungeon=Dungeon(state.Dungeon);
                if(dungeons[dungeon]!=state.Before)throw Fail("InvalidInitialization","Initial dungeon state differs from the declared baseline.");
                dungeons[dungeon]=state.After;
            }
        }
        private void Start()
        {
            switch(input.Fact)
            {
                case StageActivationFact activation:
                    if(activation.Initialization is {} initialization)Initialize(initialization);
                    Enqueue(new());
                    if(program.RaidType==2&&program.Mode==LocalRaidMode.Guide&&program.Symbols.TryGetValue("SINGLE RAID TYPE",out var singleSym))
                        Enqueue(new(new StageSymbolChangedEvent(singleSym,Source)));
                    break;
                case StageOwnerSymbolValue fact:
                    RequireAuthority(StageMechanic.AuthoritativeSymbolInputs);int old=Read(fact.Symbol);SymbolChanged(fact.Symbol,fact.Value);if(old==fact.Value)Enqueue(new());break;
                case StagePreyPreparationPulse pulse:
                    RequireAuthority(StageMechanic.AuthoritativeSymbolInputs);
                    if(before.Scope is not {RaidType:3,StageIndex:0}||pulse.Symbol is not {Key:140,Name:"PREPARE RAID"}||Read(pulse.Symbol)!=0)
                        throw Fail("InvalidFact","Prey preparation requires the idle opening latch.");
                    SymbolChanged(pulse.Symbol,1);break;
                case StageOwnerDungeonState fact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);var previous=dungeons[Dungeon(fact.Dungeon)];StateChanged(fact.Dungeon,fact.State);if(previous==fact.State)Enqueue(new());break;
                case StageOwnerDungeonOccurrence fact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);Dungeon(fact.Dungeon);
                    if(!Enum.IsDefined(fact.Kind)||fact.Kind==StageDungeonEventKind.StateChanged)throw Fail("InvalidFact","State change requires its actual state value.");
                    Enqueue(new(new StageDungeonEvent(fact.Kind,fact.Dungeon,Source)));break;
                case StageOwnerBossKilled fact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);if(fact.Monster is 0 or uint.MaxValue)throw Fail("InvalidFact","Invalid proved monster template");
                    Enqueue(new(new StageBossKilledEvent(fact.Monster,Source)));break;
                case StageOwnerMapEntered fact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);if(fact.Map.Value<=0)throw Fail("InvalidFact","Invalid proved map ID.");Enqueue(new(new StageMapEnteredEvent(fact.Map,Source)));break;
                case StageOwnerPhaseEndedFact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);Enqueue(new());break;
                case StageOwnerAreaEventFact areaFact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);Enqueue(new(new StageAreaEvent(areaFact.Kind,areaFact.AreaIndex,Source)));break;
                case StageOwnerAreaClearedFact:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);break;
                case StageOwnerTimerShiftFact shift:
                    RequireAuthority(StageMechanic.AuthoritativeDungeonEvents);
                    foreach(var kv in shift.ShiftedDueTicks)if(timers.TryGetValue(kv.Key,out var existing))
                    {
                        var updated=existing with {DueTick=kv.Value};
                        timers[kv.Key]=updated;
                        Request(new StageTimerScheduledRequest(updated));
                    }
                    Enqueue(new());break;
                case StageClockFact:
                    var due=timers.Values.Where(t=>t.DueTick<=input.ClockTick&&deps.Domain?.ShouldDeferTimer(t.Key,input.ClockTick)!=true).Select(t=>(t.DueTick,t.Sequence,Wake:new Wake(Timer:t)))
                        .Concat(deferred.Where(d=>d.DueTick<=input.ClockTick).Select(d=>(d.DueTick,d.Sequence,Wake:new Wake(Deferred:d))))
                        .OrderBy(x=>x.DueTick).ThenBy(x=>x.Sequence);
                    foreach(var item in due)Enqueue(item.Wake);Enqueue(new());break;
                default:throw Fail("InvalidFact","Unknown owner fact type; no raw-wire or direct timer-expiry fact is accepted.");
            }
        }
        internal StageExecutionPlan Run()
        {
            Start();
            while(queue.TryDequeue(out var wake))
            {
                token.ThrowIfCancellationRequested();if(++processed>limits.MaximumEvents)throw Fail("EventLimit","Event cycle/work bound exceeded.");
                StageEvent? current=wake.Event;
                if(wake.Timer is {} timer)
                {
                    if(!timers.TryGetValue(timer.Key,out var active)||active.Sequence!=timer.Sequence)continue;
                    timers.Remove(timer.Key);current=new StageTimerEndedEvent(timer.Key,Source);
                }
                if(wake.Deferred is {} reservation)
                {
                    if(!deferred.Remove(reservation))continue;
                    // This due wake already owns its FIFO position. Evaluate the
                    // actual change here; only action-derived events append later.
                    current=StateChanged(reservation.Dungeon,reservation.State,enqueue:false);if(current is null)continue;
                }
                currentEvent=current;
                foreach(var rule in stage.Rules)
                {
                    token.ThrowIfCancellationRequested();if(!Matches(rule.EventFilter,current)||!rule.AllPredicates.All(Check))continue;
                    for(int i=0;i<rule.OrderedActions.Length;i++)
                    {
                        token.ThrowIfCancellationRequested();if(actions.Count>=limits.MaximumActions)throw Fail("ActionLimit","Action work bound exceeded.");
                        var action=rule.OrderedActions[i];actions.Add(new(processed-1,rule.Ordinal,i,action));Execute(action);
                    }
                    if(cleared){Request(new StagePhaseClearedRequest());break;}
                }
                // The opening rule must consume its latch before its ship and spawn changes wake other rules.
                if(processed==1&&input.Fact is StagePreyPreparationPulse pulse)SymbolChanged(pulse.Symbol,0);
                if(cleared)queue.Clear();
            }
            token.ThrowIfCancellationRequested();long nextVersion;
            try{nextVersion=checked(before.Version+1);}catch(OverflowException){throw Fail("VersionOverflow","Snapshot version exhausted.");}
            var after=new StageExecutionState(before.Scope,nextVersion,input.ClockTick,cleared,symbols.ToImmutable(),dungeons.ToImmutable(),timers.ToImmutable(),deferred.ToImmutableArray(),sequence)
                {RuntimeBindingsIdentity=DependenciesIdentity(deps)};
            return new(before.Scope,before.Version,input.EvidenceId,DependenciesIdentity(deps),after,requests.ToImmutable(),actions.ToImmutable(),processed,false);
        }
        private bool Check(StagePredicate predicate)
        {
            token.ThrowIfCancellationRequested();
            switch(predicate)
            {
                case StageSymbolComparison p:
                    int n=Read(p.Symbol);return p.Comparison switch {StageComparison.Equal=>n==p.Constant,StageComparison.Less=>n<p.Constant,StageComparison.LessOrEqual=>n<=p.Constant,StageComparison.Greater=>n>p.Constant,StageComparison.GreaterOrEqual=>n>=p.Constant,_=>throw Fail("InvalidProgram","Unknown comparison.")};
                case StageDungeonStateEquals p:return dungeons[Dungeon(p.Dungeon)]==p.State;
                case StageDungeonTypeInCountEquals p:
                    int count=deps.Domain!.DungeonTypeInCount(Context(),p.TypeRaw,token);token.ThrowIfCancellationRequested();
                    if(count<0)throw Fail("InvalidDomainPlan","Occupancy cannot be negative.");return count==p.Count;
                case StagePhaseEndCondition p:
                    return input.Fact is StageOwnerPhaseEndedFact ended&&ended.PhaseValueRaw==p.ValueRaw;
                case StageAreaStateEquals p:
                    string areaState=deps.Domain?.AreaStateRaw(Context(),p.AreaIndex,token)
                        ??stage.Areas.SingleOrDefault(a=>a.Index==p.AreaIndex)?.InitialStateRaw
                        ??"empty";
                    token.ThrowIfCancellationRequested();
                    return string.Equals(areaState,p.StateRaw,StringComparison.Ordinal);
                default:throw Fail("InvalidProgram","Unknown predicate.");
            }
        }
        private static bool Matches(StageEvent? filter,StageEvent? current)=>filter is null||filter switch
        {
            StageSymbolChangedEvent f=>current is StageSymbolChangedEvent c&&c.Symbol==f.Symbol,
            StageDungeonEvent f=>current is StageDungeonEvent c&&c.Kind==f.Kind&&c.Dungeon==f.Dungeon,
            StageBossKilledEvent f=>current is StageBossKilledEvent c&&c.Monster==f.Monster,
            StageMapEnteredEvent f=>current is StageMapEnteredEvent c&&c.Map==f.Map,
            StageTimerEndedEvent f=>current is StageTimerEndedEvent c&&c.Key==f.Key,
            StageAreaEvent f=>current is StageAreaEvent c&&c.Kind==f.Kind&&c.AreaIndex==f.AreaIndex,
            _=>false
        };
        private long NextSequence()
        {try{return sequence=checked(sequence+1);}catch(OverflowException){throw Fail("ScheduleOverflow","Schedule sequence exhausted.");}}
        private long Due(StageAction action,Func<long> convert)
        {
            try
            {
                long delay=convert();
                if(delay<0)throw Fail("InvalidDelay","Unit adapter returned a negative delay.");
                delay=deps.Domain?.ScheduleDelayTicks(action,delay)??delay;
                if(delay<0)throw Fail("InvalidDelay","Domain returned a negative delay.");
                return checked(input.ClockTick+delay);
            }
            catch(OverflowException){throw Fail("TimeOverflow","Converted deadline exceeds the explicit clock range.");}
        }
        private void Execute(StageAction action)
        {
            try
            {
                switch(action)
                {
                    case StageSetSymbol a:
                        int value=a.Operand switch {StageConstantOperand c=>c.Value,StageSymbolOperand s=>Read(s.Symbol),_=>throw Fail("InvalidProgram","Unknown operand.")};
                        int next=a.Operation switch {StageSetOperation.AssignConstant=>value,StageSetOperation.Add=>checked(Read(a.Target)+value),StageSetOperation.Subtract=>checked(Read(a.Target)-value),_=>throw Fail("InvalidProgram","Unknown SET operation.")};
                        bool reemit=program.RaidType==6&&a.Target.Key==201&&currentEvent is not StageSymbolChangedEvent {Symbol.Key:201};
                        Write(action,a.Target,next,reemit);break;
                    case StageAssignSymbol a:Write(action,a.Target,Read(a.SourceSymbol));break;
                    case StageSubtractSymbol a:Write(action,a.Target,checked(Read(a.Target)-Read(a.SourceSymbol)));break;
                    case StageSetDungeonState a:
                        if(program.RaidType==0&&a.State==StageDungeonState.Open&&dungeons.TryGetValue(a.Dungeon,out var curDgnState)&&curDgnState==StageDungeonState.Open
                            &&stage.Dungeons.SingleOrDefault(d=>d.Id==a.Dungeon)?.HpBinding is {} resetHp&&Read(resetHp.Symbol)!=resetHp.InitialValueRaw)
                            SymbolChanged(resetHp.Symbol,resetHp.InitialValueRaw);
                        StateChanged(a.Dungeon,a.State);break;
                    case StageReserveDungeonState a:
                        if(deferred.Count>=limits.MaximumDeferredStates)throw Fail("DeferredLimit","Deferred state capacity exceeded.");
                        var reservation=new StagePendingDungeonState(a.Dungeon,a.State,a.DelayRaw,Due(a,()=>deps.ClockUnits!.DungeonStateDelayTicks(a.Dungeon,a.DelayRaw)),NextSequence());
                        deferred.Add(reservation);Request(new StageDungeonStateReservedRequest(reservation));break;
                    case StageSetTimer a:
                        if(!timers.ContainsKey(a.Key)&&timers.Count>=limits.MaximumTimers)throw Fail("TimerLimit","Timer capacity exceeded.");
                        var timer=new StagePendingTimer(a.Key,a.DurationRaw,Due(a,()=>deps.ClockUnits!.TimerDelayTicks(a.Key,a.DurationRaw)),NextSequence());
                        timers[a.Key]=timer;Request(new StageTimerScheduledRequest(timer));break;
                    case StageResetTimer a:timers.Remove(a.Key);Request(new StageTimerResetRequest(a.Key));break;
                    // A validated Ozma Guide source rule may reset timers after
                    // CLEAR PHASE. Publish the terminal request only after that cleanup.
                    case StageClearPhase:cleared=true;timers.Clear();deferred.Clear();break;
                    default:Domain(action);break;
                }
            }
            catch(OverflowException){throw Fail("ArithmeticOverflow","Checked symbol arithmetic overflowed.");}
        }
    }
}
