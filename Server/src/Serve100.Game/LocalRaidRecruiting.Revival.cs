using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    public Task<LocalRaidSharedRuntimeOutcome> ReserveRevivalAsync(LocalPlayerIdentity actor,LocalRaidSharedRunFence fence,Guid requestId,CancellationToken token=default)
        =>ReserveRevivalAsync(actor,fence,actor.Uid,requestId,token);
    public Task<LocalRaidSharedRuntimeOutcome> ReserveRevivalAsync(LocalPlayerIdentity actor,LocalRaidSharedRunFence fence,ushort targetUid,Guid requestId,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.ReserveRevival,actor,requestId,RevivalFence:fence,RevivalTargetUid:targetUid),token);
    public Task<LocalRaidSharedRuntimeOutcome> ConfirmRevivalAsync(Guid claimId,LocalRaidSharedCommittedRevival proof,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.ConfirmRevival,Id:claimId,RevivalProof:proof),token);
    public Task<LocalRaidSharedRuntimeOutcome> AbortRevivalAsync(Guid claimId,LocalRaidSharedRevivalRollback proof,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.AbortRevival,Id:claimId,RevivalRollback:proof),token);
    private static int? EffectiveCoinLimit(StageProgram program,StageExecutionState stage,LocalRaidDungeonDefinition prepared)
    {
        if(prepared.CoinLimit is {} dgnLimit)return dgnLimit;
        if(program.Stages.SingleOrDefault(s=>s.WireIndex==stage.Scope.StageIndex)?.CoinLimit is {} stageLimit)return stageLimit;
        return program.RaidType==1?8:null;
    }
    private static bool UsesPhaseSharedCoinLimit(StageProgram program,StageExecutionState stage,LocalRaidDungeonDefinition prepared)
        =>prepared.CoinLimit is null&&program.Stages.SingleOrDefault(s=>s.WireIndex==stage.Scope.StageIndex)?.CoinLimit is not null;
    public static (int Remaining,int Maximum,bool PhaseShared)? AvailableRevivalCoins(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
    {
        if(run.RevivalBudget is not {} budget)return null;
        bool phaseShared=UsesPhaseSharedCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared);
        int remaining=budget.Max-budget.Used-budget.Pending;
        if(phaseShared)
        {
            int reserved=runtime.Runs.Values.Sum(other=>other.RevivalBudget?.Pending??0);
            remaining=Math.Min(remaining,budget.Max-runtime.PhaseCoinsUsed-reserved);
        }
        return(Math.Max(0,remaining),budget.Max,phaseShared);
    }
    internal const string RevivalClockPending="Due source work must drain before reserving a revival";
    internal bool HasDueRuntimeClock(Guid raidId)
        =>_runtimeServices is not null
            &&Snapshot.Runtimes.TryGetValue(raidId,out var runtime)
            &&runtime.Phase==LocalRaidSharedRuntimePhase.Running
            &&!LocalRaidSharedSettlementGate.Pending(runtime)
            &&!PendingRevival(runtime)
            &&NextRuntimeDue(runtime) is {} due
            &&due<=_runtimeServices.Time.GetTimestamp();
    private static bool PendingRevival(LocalRaidSharedRuntime runtime)=>runtime.Runs.Values.Any(run=>run.RevivalBudget is {Pending:>0});
    private CommandEffect ReserveRevival(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRunFence fence,ushort targetUid,Guid requestId)
    {
        var runtime=RuntimeFor(state,actor);bool self=actor.Uid==targetUid;
        if(requestId==Guid.Empty||targetUid==0||runtime.Phase!=LocalRaidSharedRuntimePhase.Running||!RuntimeQualified(state,actor,runtime,self)
            ||runtime.RetiredBindings.Contains(actor)||fence.RaidId!=runtime.RaidId||fence.RuntimeGeneration!=runtime.Generation
            ||fence.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration||fence.SourceIdentity!=runtime.Stage.Scope.SourceIdentity
            ||!runtime.Runs.TryGetValue(fence.PartyId,out var run)||run.RunId!=fence.RunId||run.RoomGeneration!=fence.RoomGeneration
            ||run.Prepared.Layout.ResourceHash!=fence.LayoutHash||!AllLoaded(run))throw RuntimeBad("Revival has no exact current loaded admitted run");
        var caller=run.Members.SingleOrDefault(row=>row.Identity==actor)??throw RuntimeBad("Revival caller is not the actual run member");
        if(!self&&(caller.Life!=LocalRaidSharedMemberLife.Ready||caller.PersonalScene is {Active:true} or {AwaitingParentLoad:true}))
            throw RuntimeBad("Ally revival requires a living Ready member in the shared room");
        var member=self?caller:run.Members.SingleOrDefault(row=>row.Identity.Uid==targetUid)??throw RuntimeBad("Revival target is not in this shared run");
        if(!self&&(runtime.RetiredBindings.Contains(member.Identity)||!RuntimeQualified(state,member.Identity,runtime,true)||member.PersonalScene is {Active:true}))
            throw RuntimeBad("Ally revival target is not qualified in the shared room");
        var budget=run.RevivalBudget??throw RuntimeBad("Actual dungeon coin limit is unknown; revival is unavailable");
        var replay=budget.Claims.Values.SingleOrDefault(claim=>claim.Identity==member.Identity&&claim.DeathCycle==member.DeathCycle
            &&claim.Status!=LocalRaidSharedRevivalClaimStatus.Aborted);
        if(replay is not null)
        {
            if(replay.Status==LocalRaidSharedRevivalClaimStatus.Pending&&replay.Payer!=actor)
                throw RuntimeBad("Another party member is already reviving this target");
            return RuntimeEffect(state,null,replay.Status==LocalRaidSharedRevivalClaimStatus.Confirmed
                ?LocalRaidSharedRuntimeStatus.RevivalReplay:LocalRaidSharedRuntimeStatus.RevivalReservationReplay,runtime,run,actor:actor,revival:replay);
        }
        var prepared=_runtimeServices!.GetDungeon(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode,runtime.Stage.Scope.StageIndex,run.Prepared.Dungeon,run.Seed);
        int? preparedLimit=EffectiveCoinLimit(runtime.Reservation.Program,runtime.Stage,prepared);
        int? currentLimit=EffectiveCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared);
        if(prepared.SourceHash!=run.Prepared.SourceHash||prepared.Layout.ResourceHash!=run.Prepared.Layout.ResourceHash||preparedLimit!=budget.Max
            ||!_runtimeServices.Supports(LocalRaidSharedRuntimeEventKind.Revival,runtime.Reservation.Program,prepared))
            throw RuntimeBad("Revival prepared source or consumer changed");
        if(NextRuntimeDue(runtime) is {} due&&due<=_runtimeServices.Time.GetTimestamp())throw RuntimeBad(RevivalClockPending);
        if(member.Life!=LocalRaidSharedMemberLife.Dead||member.PersonalScene?.AwaitingParentLoad==true||member.DeathAtTick is null||member.DeathCycle==0
            ||budget.Max!=currentLimit||budget.Claims.Count>=1024||AvailableRevivalCoins(runtime,run) is not {Remaining:>0})
            throw RuntimeBad("Revival source budget or actual death cycle cannot reserve another coin");
        var claim=new LocalRaidSharedRevivalClaim(Guid.NewGuid(),requestId,fence,member.Identity,member.DeathCycle,_runtimeServices!.Time.GetTimestamp(),budget.Max,LocalRaidSharedRevivalClaimStatus.Pending)
            {PayerIdentity=self?null:actor};
        var reserved=run with {RevivalBudget=budget with {Claims=budget.Claims.Add(claim.ClaimId,claim)}};
        return PublishRuntime(state,runtime with {Runs=runtime.Runs.SetItem(run.PartyId,reserved)},LocalRaidSharedRuntimeStatus.RevivalReserved,reserved,actor,revival:claim);
    }
    private (LocalRaidSharedRuntime Runtime,LocalRaidSharedRun Run,LocalRaidSharedRevivalClaim Claim) FindRevival(LocalRaidRecruitingState state,Guid claimId)
    {
        foreach(var runtime in state.Runtimes.Values)
            foreach(var run in runtime.Runs.Values)
                if(run.RevivalBudget is {} budget&&budget.Claims.TryGetValue(claimId,out var claim))return(runtime,run,claim);
        throw RuntimeBad("Unknown shared revival claim");
    }
    private CommandEffect ConfirmRevival(LocalRaidRecruitingState state,Guid id,LocalRaidSharedCommittedRevival proof)
    {
        var (runtime,run,claim)=FindRevival(state,id);
        if(!ReferenceEquals(proof.Plan.Claim,claim)&&claim.Status==LocalRaidSharedRevivalClaimStatus.Pending)
            throw RuntimeBad("Committed self revival differs from its exact reserved claim");
        if(proof.Plan.Claim.ClaimId!=claim.ClaimId||proof.Plan.Claim.Fence!=claim.Fence||proof.Plan.Claim.Identity!=claim.Identity
            ||proof.Plan.Claim.Payer!=claim.Payer
            ||proof.Plan.Claim!=(claim with {Status=LocalRaidSharedRevivalClaimStatus.Pending}))throw RuntimeBad("Revival commit proof changed its frozen target, payer or cycle");
        if(claim.Status==LocalRaidSharedRevivalClaimStatus.Confirmed)
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.RevivalReplay,runtime,run,revival:claim);
        if(claim.Status!=LocalRaidSharedRevivalClaimStatus.Pending)throw RuntimeBad("Self revival claim no longer awaits committed proof");
        var confirmed=claim with {Status=LocalRaidSharedRevivalClaimStatus.Confirmed};var budget=run.RevivalBudget!;
        var member=run.Members.Single(row=>row.Identity==claim.Identity);
        bool restoreLife=runtime.Phase==LocalRaidSharedRuntimePhase.Running&&_participants.IsCurrent(claim.Identity)&&!runtime.RetiredBindings.Contains(claim.Identity)
            &&member.Life==LocalRaidSharedMemberLife.Dead&&member.DeathCycle==claim.DeathCycle&&run.RoomGeneration==claim.Fence.RoomGeneration;
        var revived=run with {RevivalBudget=budget with {Used=checked(budget.Used+1),Claims=budget.Claims.SetItem(id,confirmed)},
            Members=run.Members.Select(row=>row.Identity==claim.Identity&&restoreLife?row with {Life=LocalRaidSharedMemberLife.Ready,DeathAtTick=null}:row).ToImmutableArray()};
        bool phaseShared=UsesPhaseSharedCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared);
        var next=runtime with {Runs=runtime.Runs.SetItem(run.PartyId,revived),
            PhaseCoinsUsed=phaseShared?checked(runtime.PhaseCoinsUsed+1):runtime.PhaseCoinsUsed};
        // A completed debit resolves even after exact retirement. It must never rebind a replacement or resurrect an ended run.
        if(restoreLife)next=PlanRuntime(next,LocalRaidSharedRuntimeEventKind.Revival,run,revived,claim.Identity);
        return PublishRuntime(state,next,LocalRaidSharedRuntimeStatus.Revived,revived,revival:confirmed);
    }
    private CommandEffect AbortRevival(LocalRaidRecruitingState state,Guid id,LocalRaidSharedRevivalRollback proof)
    {
        var (runtime,run,claim)=FindRevival(state,id);
        if(claim.Status!=LocalRaidSharedRevivalClaimStatus.Pending||!ReferenceEquals(proof.Claim,claim))
            throw RuntimeBad("Rollback does not identify this exact pending self revival claim");
        var aborted=claim with {Status=LocalRaidSharedRevivalClaimStatus.Aborted};
        var budget=run.RevivalBudget??throw RuntimeBad("Revival budget disappeared");
        var next=run with {RevivalBudget=budget with {Claims=budget.Claims.SetItem(id,aborted)}};
        return PublishRuntime(state,runtime with {Runs=runtime.Runs.SetItem(run.PartyId,next)},LocalRaidSharedRuntimeStatus.RevivalAborted,next,revival:aborted);
    }
}
