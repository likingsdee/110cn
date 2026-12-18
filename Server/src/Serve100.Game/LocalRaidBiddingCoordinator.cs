using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidBiddingRecoveryError(Guid RaidId,Exception Cause);
public sealed record LocalRaidBiddingPumpResult(bool Changed,ImmutableArray<LocalRaidBiddingRecoveryError> Errors);

/// <summary>Finite transaction recovery work. Authority and clocks remain on
/// LocalRaidRecruiting; no player assets or second auction VM live here.</summary>
public sealed class LocalRaidBiddingCoordinator(LocalRaidRecruiting recruiting,ILocalRaidBiddingStore store,int capacity,
    TimeProvider? time=null):IAsyncDisposable
{
    private sealed class Work(LocalRaidBiddingReservation reservation)
    {
        public readonly LocalRaidBiddingReservation Reservation=reservation;
        public readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Status; //0 preparing;1 prepared;2 committed;3 rolled back;4 uncertain;5 abandoned
        public LocalRaidBiddingRollback? Rollback;
        public Exception? Original;
        public bool Reported;
    }
    private readonly object _gate=new();private readonly Dictionary<Guid,Work> _work=[];
    private readonly SemaphoreSlim _pump=new(1,1);private readonly TimeProvider _time=time??TimeProvider.System;
    private bool _closing;
    internal void Track(LocalRaidBiddingReservation reservation)
    {
        lock(_gate)
        {
            if(_closing)throw new OperationCanceledException("Auction coordinator is closing");
            if(capacity<=0||_work.Count>=capacity)throw new InvalidOperationException("Auction recovery capacity is exhausted");
            _work.Add(reservation.Id,new(reservation));
        }
    }
    internal void Prepared(LocalRaidBiddingReservation reservation)=>Mark(reservation,1);
    internal void Committed(LocalRaidBiddingReservation reservation)=>Mark(reservation,2);
    internal void Uncertain(LocalRaidBiddingReservation reservation,Exception original)=>Mark(reservation,4,original:original);
    internal void RolledBack(LocalRaidBiddingReservation reservation,LocalEntryPersistenceException error)
        =>Mark(reservation,3,LocalRaidBiddingRollback.AfterRollback(reservation,error));
    internal void Abandoned(LocalRaidBiddingReservation reservation)=>Mark(reservation,5,LocalRaidBiddingRollback.BeforeStorage(reservation));
    private void Mark(LocalRaidBiddingReservation reservation,int status,LocalRaidBiddingRollback? rollback=null,Exception? original=null)
    {
        lock(_gate)
        {
            if(!_work.TryGetValue(reservation.Id,out var work))return;
            if(!ReferenceEquals(work.Reservation,reservation))throw new InvalidDataException("Recovery work changes its original reservation");
            work.Status=status;work.Rollback=rollback;work.Original??=original;if(status>=2)work.Ready.TrySetResult();
        }
    }
    public async Task<bool> ObserveCommittedCompletionAsync(Guid raid,CancellationToken token=default)
    {
        if(recruiting.Snapshot.Auctions.ContainsKey(raid))return false;
        var proof=await LocalRaidBiddingStoredProof.ReadAsync(store,raid,token);if(proof is null)return false;
        var result=await recruiting.RegisterBiddingAsync(proof,token);
        if(result.Status is not (LocalRaidBiddingStatus.Registered or LocalRaidBiddingStatus.Replay))
            throw new InvalidDataException(result.Reason??"Durable auction was not accepted by its shared raid owner");
        return result.Status==LocalRaidBiddingStatus.Registered;
    }
    public async Task RecoverStartupAsync(CancellationToken token=default)
    {
        Guid? after=null;
        while(true)
        {
            var rows=await LocalRaidBiddingStoredProof.ReadPageAsync(store,after,token);
            foreach(var proof in rows)
            {
                var result=await recruiting.RegisterBiddingAsync(proof,token);
                if(result.Status is not (LocalRaidBiddingStatus.Registered or LocalRaidBiddingStatus.Replay))throw new InvalidDataException(result.Reason);
                // All original UTC deadlines and prices survive restart. Each
                // actual source has at most5 lots and12 finite phase transitions.
                for(int i=0;i<12;i++)
                {
                    if(!recruiting.Snapshot.Auctions.TryGetValue(proof.Auction.RaidId,out var current)
                        ||current.Phase==LocalRaidBiddingPhase.Complete||current.DueAt>_time.GetUtcNow())break;
                    var pumped=await TickAsync(token);if(!pumped.Errors.IsEmpty)throw new InvalidDataException("Auction startup recovery failed",pumped.Errors[0].Cause);
                }
            }
            if(rows.Length<64)return;after=rows[^1].Auction.RaidId;
        }
    }
    public async Task<bool> FlushAsync(LocalRaidBiddingReservation reservation,CancellationToken token=default)
    {
        await _pump.WaitAsync(token);
        try
        {
            Work? work;lock(_gate)_work.TryGetValue(reservation.Id,out work);
            if(work is null)return !recruiting.Snapshot.BiddingPending.Values.Any(pending=>pending.Id==reservation.Id);
            return await Resolve(work,token);
        }
        finally{_pump.Release();}
    }
    public async Task<LocalRaidBiddingPumpResult> TickAsync(CancellationToken token=default)
    {
        await _pump.WaitAsync(token);
        try
        {
            bool changed=false;var errors=ImmutableArray.CreateBuilder<LocalRaidBiddingRecoveryError>();Work[] all;
            lock(_gate)all=_work.Values.Where(work=>work.Status>=2).ToArray();
            foreach(var work in all)
            {
                try{changed|=await Resolve(work,token);}
                catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                catch(Exception error){Report(work,error,errors);}
            }
            foreach(var auction in recruiting.Snapshot.Auctions.Values.OrderBy(auction=>auction.RaidId))
            {
                if(auction.Phase==LocalRaidBiddingPhase.Complete||auction.DueAt>_time.GetUtcNow()
                    ||recruiting.Snapshot.BiddingPending.ContainsKey(auction.RaidId))continue;
                var reserved=await recruiting.ReserveBiddingClockAsync(auction.RaidId,token);
                if(reserved.Status!=LocalRaidBiddingStatus.Reserved)continue;
                var reservation=reserved.Reservation!;Track(reservation);bool commitStarted=false;
                try
                {
                    using(var write=await store.PrepareRaidBiddingAdvanceAsync(reservation.Before,token))
                    {Prepared(reservation);commitStarted=true;write.Commit();Committed(reservation);}
                }
                catch(LocalEntryPersistenceException error)when(commitStarted){RolledBack(reservation,error);}
                catch(Exception error)
                {if(commitStarted)Uncertain(reservation,error);else Abandoned(reservation);}
                Work work;lock(_gate)work=_work[reservation.Id];
                try{changed|=await Resolve(work,token);}
                catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                catch(Exception error){Report(work,error,errors);}
            }
            return new(changed,errors.ToImmutable());
        }
        finally{_pump.Release();}
    }
    private void Report(Work work,Exception error,ImmutableArray<LocalRaidBiddingRecoveryError>.Builder output)
    {
        lock(_gate)
        {work.Original??=error;if(work.Reported)return;work.Reported=true;output.Add(new(work.Reservation.Before.RaidId,work.Original));}
    }
    private async Task<bool> Resolve(Work work,CancellationToken token)
    {
        int status;LocalRaidBiddingRollback? rollback;lock(_gate){status=work.Status;rollback=work.Rollback;}
        if(status<2)return false;
        LocalRaidBiddingOutcome outcome;
        if(rollback is not null)outcome=await recruiting.AbortBiddingAsync(rollback,token);
        else
        {
            var proof=await LocalRaidBiddingStoredProof.ReadAsync(store,work.Reservation.Before.RaidId,token);
            if(proof is null)return false;
            outcome=await recruiting.ConfirmBiddingAsync(work.Reservation,proof,token);
            if(outcome.Status==LocalRaidBiddingStatus.Rejected)return false; // Exact original COMMIT remains unresolved; never rewrite.
        }
        if(outcome.Status is not (LocalRaidBiddingStatus.Committed or LocalRaidBiddingStatus.Replay or LocalRaidBiddingStatus.RolledBack))
            throw new InvalidDataException(outcome.Reason??"Auction durable action did not resolve its original reservation");
        lock(_gate)_work.Remove(work.Reservation.Id);return true;
    }
    public async ValueTask DisposeAsync()
    {
        Task[] ready;lock(_gate){_closing=true;ready=_work.Values.Select(work=>work.Ready.Task).ToArray();}
        await Task.WhenAll(ready);await _pump.WaitAsync();
        try
        {
            Work[] work;lock(_gate)work=_work.Values.ToArray();
            foreach(var pending in work)try{await Resolve(pending,CancellationToken.None);}catch(Exception) { }
        }
        finally{_pump.Release();_pump.Dispose();}
    }
}
