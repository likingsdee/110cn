using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalRaidStageClearStep(string Kind,Guid EvidenceId,long BeforeVersion,long AfterVersion,
    string VmBeforeHash,string VmAfterHash,string MechanicsBeforeHash,string MechanicsAfterHash,
    JsonElement Fact,string RequestsHash);
public sealed record LocalRaidStageClearProof(string Policy,StageExecutionScope Scope,ushort CharacterId,
    long CharacterRevision,long SelectionGeneration,Guid PartyId,ushort PartyIndex,Guid RunId,uint Dungeon,ushort Actor,
    string ResourceHash,string LayoutHash,string EntryReceiptHash,string DeathKey,string DeathInputHash,string DeathResultHash,
    StageSymbol HpSymbol,int HpBefore,StageDungeonState StateBefore,long Tick,long UnixSeconds,long TimestampFrequency,
    ImmutableArray<LocalRaidStageClearStep> Steps);

/// <summary>The existing qualified C39/GM death owner supplies the actual run
/// transition before its one Prepare. Script HP completion is not actor HP or
/// shared boss progress. All source effects must materialize before publication.</summary>
public sealed class LocalRaidStageBattleClear
{
    public const string Policy="LocalQualifiedSirocoOzmaPhase0ClearV1";
    public const int MaximumClockSteps=16;
    private readonly LocalRaidOwnerWitness owner;
    private readonly LocalRaidRunWitness witness;
    private readonly LocalAssetsSnapshot stock,pending;
    private readonly LocalDungeonState beforeRun,nextRun;
    private LocalRaidStageBattleClear(LocalRaidOwnerWitness owner,LocalRaidRunWitness witness,
        LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,LocalDungeonState beforeRun,LocalDungeonState nextRun,
        LocalRaidExecutionState execution,LocalRaidStageClearProof proof,ImmutableArray<StageExecutionPlan> plans)
    {this.owner=owner;this.witness=witness;this.stock=stock;this.pending=pending;this.beforeRun=beforeRun;this.nextRun=nextRun;Execution=execution;Proof=proof;Plans=plans;}
    public LocalRaidExecutionState Execution {get;}
    public LocalRaidStageClearProof Proof {get;}
    public ImmutableArray<StageExecutionPlan> Plans {get;}
    public static string Key(Guid run)=>$"raid-stage-clear:{run:N}";
    private static InvalidDataException Invalid(string message,Exception? inner=null)=>new(message,inner);
    private static string Hash<T>(T value)=>LocalRaidPreyBattleClear.Hash(value);

    // These are the corresponding ordinary phase0 HP INFO identities, frozen
    // by dungeon rather than ranges that could admit phase1/shared controls.
    internal static StageDungeonDefinition RequireSource(StageProgram program,StageExecutionScope scope,uint dungeon)
    {
        int[] keys=program.RaidType switch
        {6=>[50,51,52,53,55,56,57,54,58,59,60,61,62,63,64,65],7=>[54,55,56,57,51,58,59,60,61,52,62,53,63,64,65,66],_=>[]};
        uint first=program.RaidType==6?100000231U:100000592U;
        if(scope.StageIndex!=0||scope.RaidType!=program.RaidType||scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(program)
            ||keys.Length!=16||dungeon<first||dungeon>=first+16)
            throw Invalid("Qualified stage clear is limited to its declared ordinary Siroco/Ozma phase0 dungeon");
        var matches=program.Stages.Single(s=>s.WireIndex==0).Dungeons.Where(d=>(uint)d.Id.Value==dungeon).ToArray();
        if(matches.Length!=1||matches[0].HpBinding is not {} hp||hp.InitialValueRaw<0
            ||hp.Symbol.Key!=keys[checked((int)(dungeon-first))]||hp.Symbol.Name!=$"{dungeon} DGN HP"
            ||!program.Symbols.TryGetValue(hp.Symbol.Name,out var canonical)||canonical!=hp.Symbol
            ||program.Stages.SelectMany(s=>s.Dungeons).Count(d=>d.HpBinding?.Symbol.Key==hp.Symbol.Key)!=1)
            throw Invalid("Qualified stage clear requires an exact canonical independent HP INFO binding without phase aliases");
        return matches[0];
    }

    // The actual four gate mobs write their flags at HP<=1 and remain alive
    // for source reset/final DESTROY. A generic death cannot certify that
    // lifecycle. Keep this separate from RequireSource: active C42 also uses
    // that HP/source check and must retain its real GaveUp path.
    private static void RequireGenericTerminal(StageProgram program,StageExecutionScope scope,uint dungeon)
    {
        if(program.RaidType==6&&scope.StageIndex==0&&dungeon is >=100000231 and <=100000234
            &&program.Symbols.Values.Any(symbol=>symbol.Key is >=202 and <=206
                ||symbol.Name is "REVIVAL BOSS MONSTER" or "GATE1 KILL BOSS MONSTER" or "GATE2 KILL BOSS MONSTER"
                    or "GATE3 KILL BOSS MONSTER" or "GATE4 KILL BOSS MONSTER"))
            throw Invalid("Siroco source gates require their dedicated threshold/reset/final DESTROY consumer; ordinary death is not a gate terminal");
    }

    public static LocalRaidStageBattleClear Prepare(CommandContext context,StageProgram program,
        LocalRaidDungeonDefinition prepared,LocalAssetsSnapshot stock,LocalAssetsSnapshot pending,
        LocalDungeonState run,LocalDungeonState nextRun,LocalDungeonRoom room,ushort actor,
        LocalDungeonDeathCommand report,long tick,DateTimeOffset utc,long frequency,
        SirocoBossFormSourceBindings? forms=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var owner=LocalRaidOwnerWitness.Capture(context,program,token);
        var witness=owner.CaptureRun(context,prepared,LocalDungeonPhase.Ready,token);
        var source=RequireSource(program,owner.Scope,witness.Dungeon);RequireGenericTerminal(program,owner.Scope,witness.Dungeon);
        if(!witness.IsBattleActive||witness.Binding.CommittedClear is not null||!ReferenceEquals(run,witness.Run)
            ||stock is null||!stock.Current(owner.Account)||stock.Receipts is null||pending?.Receipts is null
            ||pending.Receipts.ContainsKey(Key(run.RunId))||stock.Receipts.ContainsKey(Key(run.RunId)))
            throw Invalid("Stage clear requires the current actual active Ready run and one new terminal receipt");
        var qualified=LocalRaidQualifiedClearTransition.Capture(context,program,prepared,owner,witness,stock,pending,run,nextRun,room,actor,report,token);
        string deathKey=qualified.DeathKey;
        var occupancy=program.RaidType==6&&owner.Scope.StageIndex==0&&LocalRaidSirocoOccupancyDefinition.Requires(program)?LocalRaidSirocoOccupancy.CaptureCurrent(context,program,prepared,token):null;
        var origin=owner.Execution.Origin!;
        if(frequency!=origin.TimestampFrequency||frequency is <1 or >1_000_000_000||utc.Offset!=TimeSpan.Zero
            ||tick<origin.StartedAtTick||tick<owner.Execution.Stage.ClockTick||utc<origin.StartedAtUtc)
            throw Invalid("Stage clear requires the unchanged paired owner clock and unit origin");
        long unix=utc.ToUnixTimeSeconds();var execution=owner.Execution;
        var plans=ImmutableArray.CreateBuilder<StageExecutionPlan>();
        var steps=ImmutableArray.CreateBuilder<LocalRaidStageClearStep>();
        void Step(StageOwnerFact fact,string kind)
        {
            token.ThrowIfCancellationRequested();
            var previous=execution;var evidence=Guid.NewGuid();
            var planner=new LocalRaidMechanicsPlanner(program,previous.Stage,previous.Mechanics,evidence,frequency,unix,program.RaidType==6?forms:null,occupancy?.ForStep(previous.Stage,token));
            var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),
                [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
            var plan=new StageRuntimeKernel().Plan(program,previous.Stage,
                new(previous.Stage.Scope,previous.Stage.Version,tick,evidence,fact),dependencies,cancellationToken:token);
            var mechanics=planner.Materialize(plan,dependencies,token);
            if(!LocalRaidClockRules.CanPublish(plan))throw Invalid("Stage clear needs an unregistered phase/run/asset/external consumer");
            execution=previous with {Stage=plan.After,Mechanics=mechanics};
            if(execution.Stage.Version!=checked(previous.Stage.Version+1)||execution.Stage.Scope!=owner.Scope
                ||!execution.Current(owner.Account,owner.Channel,owner.Raid))throw Invalid("Stage clear lost its exact owner/VM version");
            plans.Add(plan);
            var requests=plan.OrderedRequests.Select(request=>new {Type=request.GetType().FullName,
                Value=JsonSerializer.SerializeToElement(request,request.GetType())}).ToArray();
            steps.Add(new(kind,evidence,previous.Stage.Version,plan.After.Version,Hash(previous.Stage),Hash(plan.After),
                Hash(previous.Mechanics),Hash(mechanics),JsonSerializer.SerializeToElement(fact,fact.GetType()),Hash(requests)));
        }
        int clockSteps=0;
        void DrainClock()
        {
            while(LocalRaidClockRules.NextDue(execution.Stage) is {} due&&due<=tick)
            {
                if(clockSteps++>=MaximumClockSteps)throw Invalid("Stage clear same-tick clock work exceeds its explicit owner budget");
                Step(new StageClockFact(),"Clock");
            }
        }
        DrainClock();
        occupancy=occupancy?.ProposeClear(qualified,token);
        if(source.HpBinding is not {} clearHp||!execution.Stage.Symbols.TryGetValue(clearHp.Symbol.Key,out int hpBefore)||hpBefore<0
            ||!execution.Stage.Dungeons.TryGetValue(source.Id,out var stateBefore)||!Enum.IsDefined(stateBefore))
            throw Invalid("Stage clear requires the current initialized script HP/state");
        Step(new StageOwnerSymbolValue(clearHp.Symbol,program.RaidType==7?clearHp.InitialValueRaw:0),"HpProgress");
        Step(new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),"DungeonState");
        Step(new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id),"DungeonOccurrence");
        DrainClock();
        var death=pending.Receipts[deathKey];
        var proof=new LocalRaidStageClearProof(Policy,owner.Scope,owner.CharacterId,owner.CharacterRevision,owner.SelectionGeneration,
            owner.PartyId,owner.PartyIndex,witness.RunId,witness.Dungeon,actor,witness.SourceHash,witness.LayoutHash,Hash(witness.Entry!),
            deathKey,Hash(death.Input),Hash(death.Result),clearHp.Symbol,hpBefore,stateBefore,tick,unix,frequency,steps.ToImmutable());
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);token.ThrowIfCancellationRequested();
        return new(owner,witness,stock,pending,run,nextRun,execution,proof,plans.ToImmutable());
    }
    public LocalAssetsSnapshot Attach(LocalAssetsSnapshot proposed)
    {
        if(!ReferenceEquals(proposed,pending)||proposed.Receipts.ContainsKey(Key(witness.RunId)))throw Invalid("Stage clear cannot replace its original pending death assets");
        string json=JsonSerializer.Serialize(Proof);if(json.Length>65536)throw Invalid("Stage clear receipt exceeds its explicit size bound");
        string key=Key(witness.RunId);return LocalReceiptChanges.Add(proposed,new(key,json,"stage-qualified-clear"));
    }
    public LocalRaidDungeonState BindCommitted(LocalAssetsSnapshot materialized)
    {
        string key=Key(witness.RunId);
        if(materialized?.Receipts is null||materialized.Owner!=stock.Owner||materialized.Epoch!=stock.Epoch
            ||materialized.CharacterId!=stock.CharacterId||stock.Revision==long.MaxValue||materialized.Revision!=stock.Revision+1
            ||!materialized.Receipts.TryGetValue(key,out var receipt)||receipt is null||receipt.Key!=key
            ||receipt.Revision!=materialized.Revision||receipt.Input!=JsonSerializer.Serialize(Proof)||receipt.Result!="stage-qualified-clear"
            ||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty||witness.Binding.CommittedClear is not null)
            throw Invalid("Stage clear pin must be the exact full materialized receipt from its original prepared write");
        return witness.Binding with {CommittedClear=receipt};
    }
    /// <summary>Read the actual committed terminal before result/return. Full
    /// materialized pin equality is required before canonical/semantic checks;
    /// externally supplied JSON or a bare DungeonCleared flag is insufficient.</summary>
    public static LocalRaidStageClearProof ReadCommitted(CommandContext context,StageProgram program,
        LocalRaidDungeonDefinition prepared,LocalAssetsSnapshot stock,CancellationToken token=default)
    {
        var owner=LocalRaidOwnerWitness.Capture(context,program,token);
        var witness=owner.CaptureRun(context,prepared,LocalDungeonPhase.Ready,token);var run=witness.Run;
        var source=RequireSource(program,owner.Scope,witness.Dungeon);RequireGenericTerminal(program,owner.Scope,witness.Dungeon);string key=Key(run.RunId);
        if(!run.DungeonCleared||stock?.Receipts is null||!stock.Current(owner.Account)||run.Scene is null
            ||!stock.Receipts.TryGetValue(key,out var saved)||saved is null||witness.Binding.CommittedClear is not {} pin
            ||saved.Key!=key||saved.Revision<=0||saved.Revision>stock.Revision||saved.Result!="stage-qualified-clear"
            ||saved.Input is null||saved.Input.Length>65536||saved.Grants.IsDefault||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty
            ||pin.Grants.IsDefault||!pin.Grants.IsEmpty||!pin.SpecialGrants.IsDefaultOrEmpty||!LocalItemRules.SameReceipt(saved,pin))
            throw Invalid("Committed stage clear needs its current real result run and exact full materialized pin");
        LocalRaidStageClearProof proof;
        try{proof=JsonSerializer.Deserialize<LocalRaidStageClearProof>(saved.Input)??throw Invalid("Missing committed stage clear proof");}
        catch(JsonException error){throw Invalid("Malformed committed stage clear proof",error);}
        if(proof.Scope is null||string.IsNullOrEmpty(proof.HpSymbol.Name)||string.IsNullOrEmpty(proof.DeathKey)||proof.Steps.IsDefaultOrEmpty
            ||proof.Steps.Any(s=>s is null||s.Fact.ValueKind==JsonValueKind.Undefined))
            throw Invalid("Committed stage clear has missing/default nested payloads");
        if(JsonSerializer.Serialize(proof)!=saved.Input||proof.Policy!=Policy||proof.Scope!=owner.Scope
            ||proof.CharacterId!=owner.CharacterId||proof.CharacterRevision<0||proof.CharacterRevision!=saved.Revision-1
            ||proof.SelectionGeneration!=owner.SelectionGeneration||proof.PartyId!=owner.PartyId||proof.PartyIndex!=owner.PartyIndex
            ||proof.RunId!=run.RunId||proof.Dungeon!=witness.Dungeon||proof.Actor<run.ActorFirst
            ||proof.ResourceHash!=witness.SourceHash||proof.LayoutHash!=witness.LayoutHash||proof.EntryReceiptHash!=Hash(witness.Entry!)
            ||source.HpBinding is not {} clearHp||proof.HpSymbol!=clearHp.Symbol||proof.HpBefore<0||!Enum.IsDefined(proof.StateBefore)
            ||proof.TimestampFrequency!=owner.Execution.Origin!.TimestampFrequency||proof.Tick<run.StartedAtTimestamp
            ||proof.Tick<owner.Execution.Origin.StartedAtTick||proof.Tick>owner.Execution.Stage.ClockTick
            ||proof.UnixSeconds<owner.Execution.Origin.StartedAtUtc.ToUnixTimeSeconds()
            ||proof.DeathKey!=LocalDungeonCombatRules.DeathKey(run,run.Scene,proof.Actor)
            ||!stock.Receipts.TryGetValue(proof.DeathKey,out var death)||death is null||death.Revision!=saved.Revision
            ||Hash(death.Input)!=proof.DeathInputHash||Hash(death.Result)!=proof.DeathResultHash
            ||!LocalDungeonCombatRules.ReadCommittedDeath(owner.Account,stock,run,run.Scene,proof.Actor,allowScriptTerminal:false).DungeonCleared
            ||proof.Steps.IsDefaultOrEmpty||proof.Steps.Length is <3 or >MaximumClockSteps+3
            ||proof.Steps.Any(s=>s is null||s.Fact.ValueKind==JsonValueKind.Undefined))
            throw Invalid("Committed stage clear differs from its source entry death clock or exact run");
        int[] terminals=Enumerable.Range(0,proof.Steps.Length).Where(n=>proof.Steps[n].Kind=="HpProgress").ToArray();
        if(terminals.Length!=1||terminals[0]>proof.Steps.Length-3)throw Invalid("Stage clear requires one contiguous HP/state/occurrence chain");
        int start=terminals[0];
        for(int n=0;n<proof.Steps.Length;n++)
        {
            token.ThrowIfCancellationRequested();var step=proof.Steps[n];
            if(step.EvidenceId==Guid.Empty||step.BeforeVersion<witness.Binding.StageVersion||step.BeforeVersion==long.MaxValue
                ||step.AfterVersion!=step.BeforeVersion+1||step.AfterVersion>owner.Execution.Stage.Version
                ||n>0&&(step.BeforeVersion!=proof.Steps[n-1].AfterVersion||step.VmBeforeHash!=proof.Steps[n-1].VmAfterHash
                    ||step.MechanicsBeforeHash!=proof.Steps[n-1].MechanicsAfterHash)
                ||!LocalRaidOwnerWitness.Hash(step.VmBeforeHash)||!LocalRaidOwnerWitness.Hash(step.VmAfterHash)
                ||!LocalRaidOwnerWitness.Hash(step.MechanicsBeforeHash)||!LocalRaidOwnerWitness.Hash(step.MechanicsAfterHash)||!LocalRaidOwnerWitness.Hash(step.RequestsHash))
                throw Invalid("Committed stage clear plan chain is invalid");
            StageOwnerFact expected=n<start||n>start+2?new StageClockFact():n==start?new StageOwnerSymbolValue(proof.HpSymbol,program.RaidType==7?clearHp.InitialValueRaw:0)
                :n==start+1?new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared)
                :new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id);
            string kind=n<start||n>start+2?"Clock":n==start?"HpProgress":n==start+1?"DungeonState":"DungeonOccurrence";
            if(step.Kind!=kind||!JsonElement.DeepEquals(step.Fact,JsonSerializer.SerializeToElement(expected,expected.GetType())))
                throw Invalid("Committed stage clear fact order or original owner payload differs");
        }
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);token.ThrowIfCancellationRequested();return proof;
    }
    public void Revalidate(CommandContext context,StageProgram program,LocalRaidDungeonDefinition prepared,
        LocalAssetsSnapshot stock,LocalDungeonState run,LocalDungeonState next,CancellationToken token=default)
    {
        owner.Revalidate(context,program,token);witness.Revalidate(context,program,prepared,token);
        if(!ReferenceEquals(this.stock,stock)||!ReferenceEquals(beforeRun,run)||!ReferenceEquals(nextRun,next)||!stock.Current(owner.Account))
            throw Invalid("Stage clear cannot replace its actual accepted command transition");
    }
}
