using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
namespace Serve100.Game;

public sealed record LocalRaidPreyClearStep(string Kind,Guid EvidenceId,long BeforeVersion,long AfterVersion,
    string VmBeforeHash,string VmAfterHash,string MechanicsBeforeHash,string MechanicsAfterHash,
    JsonElement Fact,string RequestsHash);
public sealed record LocalRaidPreyClearProof(string Policy,StageExecutionScope Scope,ushort CharacterId,
    long CharacterRevision,long SelectionGeneration,Guid PartyId,ushort PartyIndex,Guid RunId,uint Dungeon,ushort Actor,
    string ResourceHash,string LayoutHash,string EntryReceiptHash,string DeathKey,string DeathInputHash,string DeathResultHash,
    long Tick,long UnixSeconds,long TimestampFrequency,Guid EvidenceId,Guid OperationId,
    long DomainBeforeVersion,long DomainAfterVersion,PreyAreaRunOutcome Outcome,
    ImmutableArray<PreyAreaDungeonDelta> Dungeons,ImmutableArray<LocalRaidPreyClearStep> Steps);

/// <summary>Pure same-command calculation. Only the existing qualified death owner
/// calls this before its one Prepare. This capsule does not authenticate client
/// death reports, open resources, commit assets, or publish module state.</summary>
public sealed class LocalRaidPreyBattleClear
{
    public const string Policy="LocalQualifiedPreyClearRetainV1";
    public const int MaximumClockSteps=16;
    private readonly LocalRaidOwnerWitness owner;
    private readonly LocalRaidRunWitness witness;
    private readonly LocalAssetsSnapshot stock;
    private readonly LocalAssetsSnapshot pending;
    private readonly LocalDungeonState beforeRun;
    private readonly LocalDungeonState nextRun;
    private LocalRaidPreyBattleClear(LocalRaidOwnerWitness owner,LocalRaidRunWitness witness,
        LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,LocalDungeonState beforeRun,LocalDungeonState nextRun,
        LocalRaidExecutionState execution,LocalRaidPreyClearProof proof,ImmutableArray<StageExecutionPlan> plans)
    {this.owner=owner;this.witness=witness;this.stock=stock;this.pending=pending;this.beforeRun=beforeRun;this.nextRun=nextRun;Execution=execution;Proof=proof;Plans=plans;}
    public LocalRaidExecutionState Execution {get;}
    public ImmutableArray<StageExecutionPlan> Plans {get;}
    public LocalRaidPreyClearProof Proof {get;}
    public static string Key(Guid run)=>$"raid-prey-clear:{run:N}";
    public static LocalRaidPreyBattleClear Prepare(CommandContext context,StageProgram program,
        LocalRaidDungeonDefinition prepared,LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,
        LocalDungeonState run,LocalDungeonState nextRun,LocalDungeonRoom room,ushort actor,
        LocalDungeonDeathCommand report,long tick,DateTimeOffset utc,long frequency,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var owner=LocalRaidOwnerWitness.Capture(context,program,token);
        var witness=owner.CaptureRun(context,prepared,LocalDungeonPhase.Ready,token);
        if(owner.Scope.RaidType!=3||!witness.IsBattleActive||witness.Binding.CommittedClear is not null||!ReferenceEquals(run,witness.Run)
            ||stock is null||!stock.Current(owner.Account)||stock.Receipts is null||pending is null||pending.Receipts is null||pending.Receipts.ContainsKey(Key(run.RunId))
            ||stock.Receipts.ContainsKey(Key(run.RunId)))throw Invalid("Prey clear requires the current actual active Ready run and one new terminal receipt");
        string deathKey=Qualify(owner.Account,stock,pending,run,nextRun,room,actor,report);
        var origin=owner.Execution.Origin!;
        if(frequency!=origin.TimestampFrequency||frequency is <1 or >1_000_000_000||utc.Offset!=TimeSpan.Zero
            ||tick<origin.StartedAtTick||tick<owner.Execution.Stage.ClockTick||utc<origin.StartedAtUtc)
            throw Invalid("Prey clear requires the unchanged paired owner clock and unit origin");
        long unix=utc.ToUnixTimeSeconds();
        var execution=owner.Execution;
        var steps=ImmutableArray.CreateBuilder<LocalRaidPreyClearStep>();
        var plans=ImmutableArray.CreateBuilder<StageExecutionPlan>();
        LocalRaidExecutionState Step(StageOwnerFact fact,string kind)
        {
            token.ThrowIfCancellationRequested();
            var previous=execution;var evidence=Guid.NewGuid();
            var planner=new LocalRaidMechanicsPlanner(program,previous.Stage,previous.Mechanics,evidence,frequency,unix);
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var plan=new StageRuntimeKernel().Plan(program,previous.Stage,new(previous.Stage.Scope,previous.Stage.Version,tick,evidence,fact),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(plan,dependencies,token);
            plans.Add(plan);
            if(!LocalRaidClockRules.CanPublish(plan))throw Invalid("Prey clear step needs an unregistered phase/run/asset/external consumer");
            execution=previous with {Stage=plan.After,Mechanics=mechanics};
            if(execution.Stage.Version!=checked(previous.Stage.Version+1)||execution.Stage.Scope!=owner.Scope
                ||!execution.Current(owner.Account,owner.Channel,owner.Raid))throw Invalid("Prey clear step lost its current strict VM version/owner");
            var requestValues=plan.OrderedRequests.Select(request=>new {Type=request.GetType().FullName,
                Value=JsonSerializer.SerializeToElement(request,request.GetType(),DigestOptions),
                SourceAction=request is LocalRaidPreyAreaEffect effect?JsonSerializer.SerializeToElement(effect.SourceAction,effect.SourceAction.GetType()):(JsonElement?)null}).ToArray();
            steps.Add(new(kind,evidence,previous.Stage.Version,plan.After.Version,Hash(previous.Stage),Hash(plan.After),
                Hash(previous.Mechanics),Hash(mechanics),JsonSerializer.SerializeToElement(fact,fact.GetType()),Hash(requestValues)));
            return execution;
        }
        int clockSteps=0;
        void DrainClock()
        {
            while(LocalRaidClockRules.NextDue(execution.Stage) is {} due&&due<=tick)
            {
                if(clockSteps++>=MaximumClockSteps)throw Invalid("Prey clear same-tick clock work exceeds the explicit owner budget");
                // A newly scheduled zero delay is consumed by a later explicit
                // clock fact, never eagerly inside the scheduling fact itself.
                Step(new StageClockFact(),"Clock");
            }
        }
        DrainClock();
        var areas=execution.Mechanics.PreyAreas??throw Invalid("Prey clear requires its initialized area snapshot");
        var presence=execution.Mechanics.PreyPresence??throw Invalid("Prey clear requires its explicit observed real presence");
        if(presence.Runs.IsDefault||presence.PlacementHolds.IsDefault||presence.Scope!=owner.Scope)
            throw Invalid("Prey clear presence is invalid");
        var matches=presence.Runs.Where(r=>r is not null&&r.RunId==witness.RunId&&r.PartyId==owner.PartyId).ToArray();
        if(matches.Length!=1||matches[0].Dungeon.Value!=checked((int)witness.Dungeon)
            ||!matches[0].Members.SequenceEqual(new[]{owner.CharacterId}))throw Invalid("Prey clear lacks its one exact observed registered run");
        var actual=matches[0];
        if(!areas.Areas.TryGetValue(actual.Area,out var slot)||slot.Dungeon!=actual.Dungeon.Value)
            throw Invalid("Prey clear actual placement changed before its qualified terminal");
        var evidenceId=Guid.NewGuid();var operationId=Guid.NewGuid();
        var terminal=new PreyAreaRunEndProof(owner.Scope,evidenceId,execution.Stage.Version,PreyAreaRunEndKind.Cleared,actual,presence,PreyAreaTerminalProtection.Retain);
        var afterPresence=presence with {Version=checked(presence.Version+1),Runs=presence.Runs.Remove(actual),
            PlacementHolds=presence.PlacementHolds.Add(new(actual,evidenceId))};
        var definition=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
        var policy=PreyAreaSpawnPolicy.LocalV1(frequency,0);
        var vm=execution.Stage;var domainContext=new StageDomainPlanningContext(vm.Scope,vm.Version,tick,vm.Symbols,vm.Dungeons,null);
        PreyAreaSpawnPlan core;
        try{core=PreyAreaSpawnPlanner.Plan(definition,areas,new(vm.Scope,areas.Version,operationId,areas.OwnerSeed,
            domainContext,afterPresence,new(tick,unix),new PreyAreaRunEnded(terminal)),policy,token);}
        catch(PreyAreaSpawnException error){throw Invalid("Prey qualified terminal rejected: "+error.Message,error);}
        if(core.Replay||core.Outcome is not {} outcome||outcome.EvidenceId!=evidenceId||outcome.Run!=actual
            ||outcome.Kind!=PreyAreaRunEndKind.Cleared||outcome.Protection!=PreyAreaTerminalProtection.Retain
            ||core.After.Version!=checked(areas.Version+1)||!core.Symbols.IsEmpty||!core.Areas.IsEmpty||core.Dungeons.Length!=1)
            throw Invalid("Prey clear must be one exact terminal, hold and source HP/state delta");
        var delta=core.Dungeons[0];var hp=program.Stages.Single(s=>s.WireIndex==vm.Scope.StageIndex).Dungeons.Single(d=>d.Id==actual.Dungeon).HpBinding?.Symbol;
        if(hp is null||delta.Dungeon!=actual.Dungeon||delta.HpSymbol!=hp.Value
            ||delta.HpBefore!=vm.Symbols[hp.Value.Key]||delta.HpAfter!=0||delta.StateBefore!=vm.Dungeons[actual.Dungeon]
            ||delta.StateAfter!=StageDungeonState.Cleared)throw Invalid("Qualified clear delta differs from exact current source HP/state");
        execution=execution with {Mechanics=execution.Mechanics with {PreyAreas=core.After,PreyPresence=afterPresence}};
        Step(new StageOwnerSymbolValue(delta.HpSymbol,delta.HpAfter),"HpProgress");
        Step(new StageOwnerDungeonState(delta.Dungeon,delta.StateAfter),"DungeonState");
        Step(new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,delta.Dungeon),"DungeonOccurrence");
        DrainClock();
        var receipt=pending.Receipts[deathKey];
        var proof=new LocalRaidPreyClearProof(Policy,owner.Scope,owner.CharacterId,owner.CharacterRevision,
            owner.SelectionGeneration,owner.PartyId,owner.PartyIndex,run.RunId,witness.Dungeon,actor,witness.SourceHash,witness.LayoutHash,
            Hash(witness.Entry!),deathKey,Hash(receipt.Input),Hash(receipt.Result),tick,unix,frequency,evidenceId,operationId,
            areas.Version,core.After.Version,outcome,core.Dungeons,steps.ToImmutable());
        token.ThrowIfCancellationRequested();owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);
        return new(owner,witness,stock,pending,run,nextRun,execution,proof,plans.ToImmutable());
    }
    public LocalAssetsSnapshot Attach(LocalAssetsSnapshot proposed)
    {
        if(!ReferenceEquals(proposed,pending)||proposed.Receipts.ContainsKey(Key(witness.RunId)))throw Invalid("Clear proof cannot replace its exact proposed death assets");
        string json=JsonSerializer.Serialize(Proof);if(json.Length>65536)throw Invalid("Clear proof exceeds its bounded durable receipt size");
        string key=Key(witness.RunId);return LocalReceiptChanges.Add(proposed,new(key,json,"prey-qualified-clear-retained"));
    }
    /// <summary>Called only after the original prepared-gameplay validation.
    /// Pin the entire actual materialized receipt in the same successful module
    /// publication as Account/Assets/Run/Execution. This does not commit it.</summary>
    public LocalRaidDungeonState BindCommitted(LocalAssetsSnapshot materialized)
    {
        string key=Key(witness.RunId);
        if(materialized is null||materialized.Receipts is null||materialized.Owner!=stock.Owner||materialized.Epoch!=stock.Epoch
            ||materialized.CharacterId!=stock.CharacterId||stock.Revision==long.MaxValue||materialized.Revision!=stock.Revision+1
            ||!materialized.Receipts.TryGetValue(key,out var receipt)||receipt is null||receipt.Key!=key
            ||receipt.Revision!=materialized.Revision||receipt.Input!=JsonSerializer.Serialize(Proof)
            ||receipt.Result!="prey-qualified-clear-retained"||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty
            ||!receipt.SpecialGrants.IsDefaultOrEmpty||witness.Binding.CommittedClear is not null)
            throw Invalid("Qualified clear pin must be the exact full materialized receipt from its original prepared write");
        return witness.Binding with {CommittedClear=receipt};
    }
    public void Revalidate(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalAssetsSnapshot stock,LocalDungeonState run,LocalDungeonState next,CancellationToken token=default)
    {
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);
        if(!ReferenceEquals(this.stock,stock)||!ReferenceEquals(beforeRun,run)||!ReferenceEquals(nextRun,next)
            ||!stock.Current(owner.Account))throw Invalid("Prey clear cannot replace its original command assets or accepted run transition");
    }
    /// <summary>Read-only consistency validation for the actual return/result owner.
    /// A bare DungeonCleared flag or Core hold is insufficient. This reader binds
    /// the committed paired death+clear receipts, original entry and current hold;
    /// it is not authentication of arbitrary externally supplied JSON.</summary>
    public static LocalRaidPreyClearProof ReadCommitted(CommandContext context,StageProgram program,
        LocalRaidDungeonDefinition prepared,LocalAssetsSnapshot stock,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var owner=LocalRaidOwnerWitness.Capture(context,program,token);
        var witness=owner.CaptureRun(context,prepared,LocalDungeonPhase.Ready,token);
        var run=witness.Run;var execution=owner.Execution;
        if(owner.Scope.RaidType!=3||!run.DungeonCleared||stock is null||!stock.Current(owner.Account)||stock.Receipts is null
            ||execution.Mechanics.PreyAreas is not {} areas||execution.Mechanics.PreyPresence is not {} presence
            ||presence.Runs.IsDefault||presence.PlacementHolds.IsDefault)
            throw Invalid("Committed Prey clear needs the current real cleared Ready run and explicit domain/presence");
        string key=Key(run.RunId);
        if(!stock.Receipts.TryGetValue(key,out var saved)||saved is null||witness.Binding.CommittedClear is not {} committed
            ||saved.Key!=key||saved.Revision<=0||saved.Revision>stock.Revision
            ||saved.Result!="prey-qualified-clear-retained"||saved.Input is null||saved.Input.Length>65536
            ||saved.Grants.IsDefault||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty
            ||committed.Grants.IsDefault||!committed.Grants.IsEmpty||!committed.SpecialGrants.IsDefaultOrEmpty
            ||!LocalItemRules.SameReceipt(saved,committed))
            throw Invalid("Committed qualified Prey clear receipt is absent or malformed");
        LocalRaidPreyClearProof proof;
        try{proof=JsonSerializer.Deserialize<LocalRaidPreyClearProof>(saved.Input)??throw Invalid("Missing qualified clear proof");}
        catch(JsonException error){throw Invalid("Malformed qualified clear proof JSON",error);}
        if(proof.Steps.IsDefaultOrEmpty||proof.Dungeons.IsDefaultOrEmpty
            ||proof.Steps.Any(step=>step is null||step.Fact.ValueKind==JsonValueKind.Undefined)
            ||proof.Dungeons.Any(delta=>delta is null)||proof.Outcome?.Run is not {} shapedRun||shapedRun.Members.IsDefault)
            throw Invalid("Committed clear proof has missing/default nested payloads");
        if(JsonSerializer.Serialize(proof)!=saved.Input||proof.Policy!=Policy||proof.Scope!=owner.Scope
            ||proof.CharacterId!=owner.CharacterId||proof.CharacterRevision<0||proof.CharacterRevision!=saved.Revision-1
            ||proof.SelectionGeneration!=owner.SelectionGeneration||proof.PartyId!=owner.PartyId||proof.PartyIndex!=owner.PartyIndex
            ||proof.RunId!=run.RunId||proof.Dungeon!=witness.Dungeon||proof.Actor<run.ActorFirst
            ||proof.ResourceHash!=witness.SourceHash||proof.LayoutHash!=witness.LayoutHash||proof.EntryReceiptHash!=Hash(witness.Entry!)
            ||proof.EvidenceId==Guid.Empty||proof.OperationId==Guid.Empty||proof.TimestampFrequency!=execution.Origin!.TimestampFrequency
            ||proof.Tick<run.StartedAtTimestamp||proof.Tick<execution.Origin.StartedAtTick||proof.Tick>execution.Stage.ClockTick
            ||proof.UnixSeconds<execution.Origin.StartedAtUtc.ToUnixTimeSeconds()
            ||proof.DomainBeforeVersion is <0 or long.MaxValue||proof.DomainAfterVersion!=proof.DomainBeforeVersion+1
            ||areas.Version<proof.DomainAfterVersion||proof.Dungeons.IsDefault||proof.Dungeons.Length!=1
            ||proof.Dungeons[0] is not {} delta||proof.Outcome is not {} outcome||outcome.Run is not {} actual
            ||actual.Members.IsDefaultOrEmpty||!actual.Members.SequenceEqual(new[]{owner.CharacterId})
            ||actual.PartyId!=owner.PartyId||actual.RunId!=run.RunId||actual.Dungeon.Value!=checked((int)witness.Dungeon)
            ||outcome.Scope!=owner.Scope||outcome.EvidenceId!=proof.EvidenceId||outcome.Kind!=PreyAreaRunEndKind.Cleared
            ||outcome.Protection!=PreyAreaTerminalProtection.Retain||proof.Steps.IsDefault||proof.Steps.Length is <3 or >MaximumClockSteps+3)
            throw Invalid("Committed clear proof differs from its current source/run/entry/clock/terminal contract");
        var definition=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
        var policy=PreyAreaSpawnPolicy.LocalV1(proof.TimestampFrequency,0);
        try{PreyAreaSpawnEngine.ValidatePresenceBinding(definition,areas,policy,presence);}
        catch(PreyAreaSpawnException error){throw Invalid("Committed clear presence no longer matches the actual domain",error);}
        bool SameRun(PreyAreaRunBinding other)=>other is not null&&other.Area==actual.Area&&other.Dungeon==actual.Dungeon
            &&other.PartyId==actual.PartyId&&other.RunId==actual.RunId&&!other.Members.IsDefault&&other.Members.SequenceEqual(actual.Members);
        if(presence.Runs.Any(r=>r.RunId==run.RunId)||presence.PlacementHolds.Count(h=>h is not null&&h.EvidenceId==proof.EvidenceId&&SameRun(h.Run))!=1
            ||!areas.Receipts.TryGetValue(proof.OperationId,out var operation)||operation.ExpectedVersion!=proof.DomainBeforeVersion
            ||!LocalRaidOwnerWitness.Hash(operation.InputIdentity)||!areas.Areas.TryGetValue(actual.Area,out var slot)||slot.Dungeon!=actual.Dungeon.Value)
            throw Invalid("Committed clear lacks its exact retained hold or consumed terminal domain operation");
        var source=program.Stages.Single(s=>s.WireIndex==owner.Scope.StageIndex).Dungeons.Single(d=>d.Id==actual.Dungeon);
        if(delta.Dungeon!=actual.Dungeon||delta.HpSymbol!=source.HpBinding?.Symbol||delta.HpBefore<0||delta.HpAfter!=0||delta.StateAfter!=StageDungeonState.Cleared
            ||!Enum.IsDefined(delta.StateBefore)||proof.DeathKey!=LocalDungeonCombatRules.DeathKey(run,run.Scene!,proof.Actor)
            ||!stock.Receipts.TryGetValue(proof.DeathKey,out var death)||death is null||death.Key!=proof.DeathKey||death.Revision!=saved.Revision
            ||Hash(death.Input)!=proof.DeathInputHash||Hash(death.Result)!=proof.DeathResultHash
            ||!LocalDungeonCombatRules.ReadCommittedDeath(owner.Account,stock,run,run.Scene!,proof.Actor,allowScriptTerminal:false).DungeonCleared)
            throw Invalid("Committed clear differs from its actual source HP and same-transaction qualified death");
        var terminalSteps=Enumerable.Range(0,proof.Steps.Length).Where(n=>proof.Steps[n]?.Kind=="HpProgress").ToArray();
        if(terminalSteps.Length!=1||terminalSteps[0]>proof.Steps.Length-3)throw Invalid("Committed clear requires one contiguous HP/state/occurrence chain");
        int coreIndex=terminalSteps[0];
        for(int n=0;n<proof.Steps.Length;n++)
        {
            var step=proof.Steps[n];
            if(step is null||step.EvidenceId==Guid.Empty||step.BeforeVersion<witness.Binding.StageVersion
                ||step.BeforeVersion==long.MaxValue||step.AfterVersion!=step.BeforeVersion+1||step.AfterVersion>execution.Stage.Version
                ||n>0&&(step.BeforeVersion!=proof.Steps[n-1].AfterVersion||step.VmBeforeHash!=proof.Steps[n-1].VmAfterHash
                    ||n!=coreIndex&&step.MechanicsBeforeHash!=proof.Steps[n-1].MechanicsAfterHash)
                ||!LocalRaidOwnerWitness.Hash(step.VmBeforeHash)||!LocalRaidOwnerWitness.Hash(step.VmAfterHash)
                ||!LocalRaidOwnerWitness.Hash(step.MechanicsBeforeHash)||!LocalRaidOwnerWitness.Hash(step.MechanicsAfterHash)
                ||!LocalRaidOwnerWitness.Hash(step.RequestsHash))throw Invalid("Committed clear VM plan chain is invalid");
            StageOwnerFact expected=n<coreIndex||n>coreIndex+2?new StageClockFact():n==coreIndex?new StageOwnerSymbolValue(delta.HpSymbol,0)
                :n==coreIndex+1?new StageOwnerDungeonState(delta.Dungeon,StageDungeonState.Cleared)
                :new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,delta.Dungeon);
            string kind=n<coreIndex||n>coreIndex+2?"Clock":n==coreIndex?"HpProgress":n==coreIndex+1?"DungeonState":"DungeonOccurrence";
            if(step.Kind!=kind||!JsonElement.DeepEquals(step.Fact,JsonSerializer.SerializeToElement(expected,expected.GetType())))
                throw Invalid("Committed clear fact order or actual typed owner payload differs");
        }
        if(outcome.StageVersion!=proof.Steps[coreIndex].BeforeVersion)throw Invalid("Committed terminal does not precede its actual HP/state/occurrence VM chain");
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);token.ThrowIfCancellationRequested();
        return proof;
    }
    internal static string Qualify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot pending,
        LocalDungeonState run,LocalDungeonState next,LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report)
    {
        if(!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.DungeonCleared||run.RunId==Guid.Empty
            ||run.Definition is null||run.InCinematicLayer||run.Scene!=room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||run.Death is not null||account.Selected!.Gameplay.Progression.Hp==0||!next.Current(account)
            ||next.Phase!=run.Phase||next.RunId!=run.RunId||!ReferenceEquals(next.Definition,run.Definition)
            ||next.Scene!=room||next.ActorFirst!=run.ActorFirst||!next.DungeonCleared||run.DeadActors.Contains(actor)
            ||!next.DeadActors.SetEquals(run.DeadActors.Add(actor)))throw Invalid("Clear proof requires its exact first actual Ready run death transition");
        int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index].Dummy||room.Monsters[index].AiScriptIndex is not null
            ||report.ActorKey!=actor||report.ReportedOwnerKey!=account.Selected.Id||!LocalDungeonCombatRules.BodyMatches(report))
            throw Invalid("Prey clear actor must be an actual ordinary generated attributed monster");
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(before.Receipts.ContainsKey(key)||!pending.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=0
            ||pending.Owner!=before.Owner||pending.Epoch!=before.Epoch||pending.CharacterId!=before.CharacterId)
            throw Invalid("Prey clear needs the exact new pending death receipt");
        LocalDungeonDeathReceiptInput input;LocalDungeonDeathReceiptResult result;
        try{input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)??throw Invalid("Missing death input");
            result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)??throw Invalid("Missing death result");}
        catch(JsonException error){throw Invalid("Malformed qualified death receipt",error);}
        if(input.Source!=(report.GmAuthorized?LocalDungeonCombatRules.GmSource:LocalDungeonCombatRules.Source)
            ||input.Version!=(report.GmAuthorized?LocalDungeonCombatRules.GmVersion:LocalDungeonCombatRules.Version)
            ||input.Class!=(report.GmAuthorized?0:1)||input.Opcode!=(report.GmAuthorized?0:39)
            ||input.CleanupBossActor!=0||input.CompanionActor!=0||input.ScriptTerminal is not null||input.SummonedActor is not null
            ||input.StormCleanup is not null||input.Dummy||input.AiScriptIndex is not null
            ||report.GmAuthorized&&(report.CompleteBody.Length!=74||report.CompleteBody[30]!=0)
            ||LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[index],report,input.ExperienceHash,input.ExperienceAward)!=receipt.Input
            ||JsonSerializer.Serialize(result)!=receipt.Result||result.Actor!=actor||result.ExperienceAward>input.ExperienceAward
            ||result.Maps.IsDefault||!result.Maps.SequenceEqual(LocalDungeonCombatRules.RoomMaps(room))
            ||result.Totals.IsDefault||!result.Totals.SequenceEqual(next.MonsterExperienceTotals)
            ||result.ClearElapsedMilliseconds!=next.ClearElapsedMilliseconds)throw Invalid("Prey clear death source differs from its accepted actual actor/report/result");
        bool roomClear=LocalDungeonCombatRules.RoomCleared(next,room)&&!run.ClearedRooms.Contains((room.X,room.Y));
        bool cleared=!run.DungeonCleared&&roomClear&&room.X==run.Definition.BossX&&room.Y==run.Definition.BossY
            &&(run.Definition.Tournament is not null?LocalTournamentRules.Completed(next):LocalDungeonCombatRules.DungeonClearEvidence(next,room,false));
        if(!cleared||!result.RoomCleared||!result.DungeonCleared
            ||!next.ClearedRooms.SetEquals(run.ClearedRooms.Add((room.X,room.Y))))throw Invalid("Prey clear lacks the executor's same actual dungeon-clear evidence");
        // Do not apply or authorize Battle Pass events here. Its existing store
        // preparation remains the only owner of those rewards/progress effects.
        return key;
    }
    internal static string Hash<T>(T value)
    {
        using var buffer=new MemoryStream();using(var writer=new Utf8JsonWriter(buffer))Write(writer,JsonSerializer.SerializeToElement(value,DigestOptions));
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
    private static readonly JsonSerializerOptions DigestOptions=new(){Converters={new DungeonIdDigest(),new TimerKeyDigest()}};
    // Digest representation only. No request/image is deserialized or authorized
    // by these writers; the actual Kernel/materializer already validated it.
    private sealed class DungeonIdDigest:JsonConverter<StageDungeonId>
    {
        public override StageDungeonId Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException("Digest writer only");
        public override void Write(Utf8JsonWriter writer,StageDungeonId value,JsonSerializerOptions options)=>writer.WriteNumberValue(value.Value);
        public override void WriteAsPropertyName(Utf8JsonWriter writer,StageDungeonId value,JsonSerializerOptions options)=>writer.WritePropertyName(value.Value.ToString(CultureInfo.InvariantCulture));
    }
    private sealed class TimerKeyDigest:JsonConverter<StageTimerKey>
    {
        public override StageTimerKey Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)=>throw new NotSupportedException("Digest writer only");
        public override void Write(Utf8JsonWriter writer,StageTimerKey value,JsonSerializerOptions options)
        {writer.WriteStartArray();writer.WriteNumberValue((int)value.Family);writer.WriteNumberValue(value.RawA);writer.WriteNumberValue(value.RawB);writer.WriteEndArray();}
        public override void WriteAsPropertyName(Utf8JsonWriter writer,StageTimerKey value,JsonSerializerOptions options)
            =>writer.WritePropertyName(FormattableString.Invariant($"{(int)value.Family}:{value.RawA}:{value.RawB}"));
    }
    private static void Write(Utf8JsonWriter writer,JsonElement element)
    {
        switch(element.ValueKind)
        {
            case JsonValueKind.Object:writer.WriteStartObject();foreach(var item in element.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal)){writer.WritePropertyName(item.Name);Write(writer,item.Value);}writer.WriteEndObject();break;
            case JsonValueKind.Array:writer.WriteStartArray();foreach(var item in element.EnumerateArray())Write(writer,item);writer.WriteEndArray();break;
            default:element.WriteTo(writer);break;
        }
    }
    private static InvalidDataException Invalid(string message,Exception? inner=null)=>new(message,inner);
}
