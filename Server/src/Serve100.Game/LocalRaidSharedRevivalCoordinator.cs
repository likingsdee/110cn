using System.Runtime.ExceptionServices;

namespace Serve100.Game;

public sealed class LocalRaidSharedRevivalCoordinator:IAsyncDisposable
{
    private sealed class Work(LocalRaidSharedRevivalClaim claim)
    {
        public readonly LocalRaidSharedRevivalClaim Claim=claim;
        public LocalRaidSharedRevivalPlan? Plan;
        public Task<LocalRaidSharedRuntimeOutcome> Task=null!;
        public Exception? Uncertain;
        public long NextRecovery;
    }
    private readonly object _gate=new();
    private readonly SemaphoreSlim _reservations=new(1,1);
    private readonly Dictionary<Guid,Work> _pending=[];
    private readonly LocalRaidRecruiting _recruiting;
    private readonly ILocalEntryStore _entries;
    private readonly ILocalAssetsStore _assets;
    private readonly int _capacity;
    private readonly CancellationTokenSource _stop=new();
    private Task? _disposal;
    public LocalRaidSharedRevivalCoordinator(LocalRaidRecruiting recruiting,ILocalEntryStore entries,ILocalAssetsStore assets,int capacity)
    {
        if(capacity<1)throw new ArgumentOutOfRangeException(nameof(capacity));
        _recruiting=recruiting;_entries=entries;_assets=assets;_capacity=capacity;
    }
    public Task<LocalRaidSharedRuntimeOutcome> ReviveAsync(LocalPlayerIdentity actor,LocalRaidSharedRunFence fence,CancellationToken token=default)
        =>ReviveAsync(actor,fence,actor.Uid,token);
    public async Task<LocalRaidSharedRuntimeOutcome> ReviveAsync(LocalPlayerIdentity actor,LocalRaidSharedRunFence fence,ushort targetUid,CancellationToken token=default)
    {
        Work? work=null;
        using var admission=CancellationTokenSource.CreateLinkedTokenSource(token,_stop.Token);
        await _reservations.WaitAsync(admission.Token);
        try
        {
            admission.Token.ThrowIfCancellationRequested();
            // Drain due shared clock work before reserving a coin so a revival
            // inside the background polling interval is not rejected by an unpolled due tick.
            bool clockChanged=await DrainDueClockAsync(fence.RaidId);
            Guid requestId=Guid.NewGuid();
            // Once accepted, a socket cancellation cannot abandon the newly
            // published budget claim before its coordinator has registered it.
            var reserved=await _recruiting.ReserveRevivalAsync(actor,fence,targetUid,requestId,CancellationToken.None);
            if(reserved is {Result:LocalRaidSharedRuntimeStatus.Rejected,Reason:LocalRaidRecruiting.RevivalClockPending})
            {
                clockChanged|=await DrainDueClockAsync(fence.RaidId);
                reserved=await _recruiting.ReserveRevivalAsync(actor,fence,targetUid,requestId,CancellationToken.None);
            }
            if(reserved.RevivalClaim is not {Status:LocalRaidSharedRevivalClaimStatus.Pending} claim)
                return clockChanged?reserved with {Changed=true}:reserved;
            bool unavailable;
            lock(_gate)
            {
                unavailable=_disposal is not null||!_pending.ContainsKey(claim.ClaimId)&&_pending.Count>=_capacity;
                if(!unavailable)
                {
                    if(!_pending.TryGetValue(claim.ClaimId,out work))
                    {work=new(claim);_pending.Add(claim.ClaimId,work);work.Task=ExecuteAsync(work);}
                    else if(work.Uncertain is not null&&work.Task.IsCompleted){_=work.Task.Exception;work.Task=ResolveAsync(work);}
                }
            }
            if(unavailable)
            {
                // Only this request's new reservation is proved to have never
                // reached storage. A replay may belong to uncertain old work.
                var released=reserved.Result==LocalRaidSharedRuntimeStatus.RevivalReserved
                    ?await _recruiting.AbortRevivalAsync(claim.ClaimId,LocalRaidSharedRevivalRollback.Uncommitted(claim),CancellationToken.None):reserved;
                return released with {Result=LocalRaidSharedRuntimeStatus.Rejected,Reason="Shared revival work capacity is unavailable"};
            }
        }
        finally{_reservations.Release();}
        return await work!.Task.WaitAsync(token);
    }
    private async Task<bool> DrainDueClockAsync(Guid raidId)
    {
        bool changed=false;
        for(int step=0;step<8&&_recruiting.HasDueRuntimeClock(raidId);step++)
        {
            var clock=await _recruiting.AdvanceRuntimeClockAsync(raidId,CancellationToken.None);
            if(clock.Changed)changed=true;
            if(clock.Result is LocalRaidSharedRuntimeStatus.ClockSkipped or LocalRaidSharedRuntimeStatus.Rejected)break;
        }
        return changed;
    }
    private async Task<LocalRaidSharedRuntimeOutcome> ExecuteAsync(Work work)
    {
        await Task.Yield();IPreparedLocalAssetsWrite? write=null;bool commitStarted=false,finished=false;
        try
        {
            var actor=work.Claim.Payer;
            if(!_recruiting.TryGetIdentity(actor.Session.Id,out var actual)||actual!=actor)throw new LocalEntryLeaseException();
            var account=await _entries.ReadLocalEntryAsync(actor.OwnerGuid,actor.Epoch,_stop.Token);
            var stock=await _assets.ReadAssetsAsync(account,_stop.Token);
            work.Plan=LocalRaidSharedRevivalRules.Plan(work.Claim,account,stock);
            write=await _assets.PrepareGameplayChangeAsync(account,stock,work.Plan.Character,work.Plan.Assets,_stop.Token);
            _stop.Token.ThrowIfCancellationRequested();
            LocalPreparedGameplayProof.Validate(write,account,stock,work.Plan.Character,work.Plan.Assets);
            if(!_recruiting.TryGetIdentity(actor.Session.Id,out actual)||actual!=actor)throw new LocalEntryLeaseException();
            commitStarted=true;
            var proof=LocalRaidSharedCommittedRevival.Commit(work.Plan,write);
            var confirmed=await _recruiting.ConfirmRevivalAsync(work.Claim.ClaimId,proof,CancellationToken.None);
            if(confirmed.Result is not (LocalRaidSharedRuntimeStatus.Revived or LocalRaidSharedRuntimeStatus.RevivalReplay))
                throw new InvalidOperationException("Committed revival requires exact confirmation recovery: "+confirmed.Reason);
            finished=true;return confirmed;
        }
        catch(LocalRaidSharedRevivalRolledBackException rolledBack)
        {
            write?.Dispose();write=null;
            var result=await _recruiting.AbortRevivalAsync(work.Claim.ClaimId,rolledBack.Proof,CancellationToken.None);
            finished=true;return result;
        }
        catch(Exception error) when(!commitStarted)
        {
            write?.Dispose();write=null;
            var result=await _recruiting.AbortRevivalAsync(work.Claim.ClaimId,LocalRaidSharedRevivalRollback.Uncommitted(work.Claim),CancellationToken.None);
            finished=true;return result with {Reason=error.Message};
        }
        catch(Exception error)
        {
            work.Uncertain=error;try{write?.Dispose();}catch(Exception) { }write=null;
            return await ResolveAsync(work);
        }
        finally
        {
            write?.Dispose();if(finished)await RemoveFinishedAsync(work);
        }
    }
    private async Task<LocalRaidSharedRuntimeOutcome> ResolveAsync(Work work)
    {
        await Task.Yield();
        try
        {
            if(work.Plan is not {} plan)throw new InvalidOperationException("Uncertain revival has no frozen plan");
            var proof=await LocalRaidSharedCommittedRevival.ResolveAsync(plan,_entries,_assets,CancellationToken.None);
            if(proof is null)throw new InvalidOperationException("The revival commit is unresolved");
            var result=await _recruiting.ConfirmRevivalAsync(work.Claim.ClaimId,proof,CancellationToken.None);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.Revived or LocalRaidSharedRuntimeStatus.RevivalReplay))
                throw new InvalidOperationException("The resolved revival was not confirmed");
            await RemoveFinishedAsync(work);work.Uncertain=null;return result;
        }
        catch(Exception) when(work.Uncertain is not null)
        {ExceptionDispatchInfo.Capture(work.Uncertain).Throw();throw;}
    }
    private async Task RemoveFinishedAsync(Work work)
    {
        // ReserveRevival may already have returned this Pending claim while its
        // caller is still on the way to _gate. Keep the original Work available
        // until that complete owner-read/registration window has joined it.
        await _reservations.WaitAsync();
        try
        {
            lock(_gate)
                if(_pending.TryGetValue(work.Claim.ClaimId,out var current)&&ReferenceEquals(current,work))
                    _pending.Remove(work.Claim.ClaimId);
        }
        finally{_reservations.Release();}
    }
    public async Task<bool> RecoverPendingAsync(CancellationToken token=default)
    {
        var attempts=new List<(Task<LocalRaidSharedRuntimeOutcome> Task,Exception Original)>();
        lock(_gate)
        {
            if(_disposal is not null)return false;
            long now=Environment.TickCount64;
            foreach(var work in _pending.Values)
                if(work.Uncertain is {} original&&work.Task.IsCompleted&&now>=work.NextRecovery)
                {
                    work.NextRecovery=checked(now+1000);_=work.Task.Exception;work.Task=ResolveAsync(work);attempts.Add((work.Task,original));
                }
        }
        bool changed=false;
        foreach(var attempt in attempts)
            try{var result=await attempt.Task.WaitAsync(token);changed|=result.Changed;}
            catch(Exception error)when(ReferenceEquals(error,attempt.Original))
            { /* Retain the exact unresolved claim and its original failure. */ }
        return changed;
    }
    public ValueTask DisposeAsync(){lock(_gate)return new(_disposal??=StopAsync());}
    private async Task StopAsync()
    {
        await Task.Yield();_stop.Cancel();Task[] tasks;
        await _reservations.WaitAsync();
        try{lock(_gate)tasks=_pending.Values.Select(work=>(Task)work.Task).ToArray();}
        finally{_reservations.Release();} // Completion cleanup may need this semaphore before its Task can finish.
        try{await Task.WhenAll(tasks);}finally{_stop.Dispose();_reservations.Dispose();}
    }
}
