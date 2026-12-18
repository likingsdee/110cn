using System.Collections.Immutable;
using System.Runtime.ExceptionServices;

namespace Serve100.Game;

/// <summary>Coordinates one reserved admission with the existing store. It owns
/// bounded in-flight work, never raid membership or a writable asset cache.</summary>
public sealed class LocalRaidSharedAdmissionCoordinator:IAsyncDisposable
{
    private sealed class Operation(LocalRaidSharedRuntimeReservation reservation)
    {
        public readonly LocalRaidSharedRuntimeReservation Reservation=reservation;
        public LocalRaidSharedAdmissionRequest? Request;
        public Task<LocalRaidSharedRuntimeOutcome> Task=null!;
        public Exception? Uncertain;
        public long NextRecovery;
    }
    private readonly object _gate=new();
    private readonly SemaphoreSlim _reservations=new(1,1);
    private readonly Dictionary<Guid,Operation> _operations=[];
    private readonly LocalRaidRecruiting _recruiting;
    private readonly ILocalEntryStore _entries;
    private readonly ILocalAssetsStore _assets;
    private readonly ILocalRaidSharedAdmissionStore _store;
    private readonly int _capacity;
    private readonly CancellationTokenSource _stop=new();
    private Task? _disposal;

    public LocalRaidSharedAdmissionCoordinator(LocalRaidRecruiting recruiting,ILocalEntryStore entries,ILocalAssetsStore assets,
        ILocalRaidSharedAdmissionStore store,int capacity)
    {
        if(capacity<1)throw new ArgumentOutOfRangeException(nameof(capacity));
        _recruiting=recruiting;_entries=entries;_assets=assets;_store=store;_capacity=capacity;
    }
    public async Task<LocalRaidSharedRuntimeOutcome> StartAsync(LocalPlayerIdentity leader,CancellationToken token=default)
    {
        Operation? operation=null;
        using var admission=CancellationTokenSource.CreateLinkedTokenSource(token,_stop.Token);
        await _reservations.WaitAsync(admission.Token);
        try
        {
            var current=await _recruiting.ReadRuntimeAsync(leader,admission.Token);
            if(current.Runtime is {Phase:LocalRaidSharedRuntimePhase.Running})
                return current.Reservation?.Raid.Leader==leader?current with {Result=LocalRaidSharedRuntimeStatus.ActivationReplay}
                    :current with {Result=LocalRaidSharedRuntimeStatus.Rejected,Reason="Only the actual raid leader can replay its start"};
            lock(_gate)
                if(_disposal is not null||_operations.Count>=_capacity
                    &&(current.Reservation is null||!_operations.ContainsKey(current.Reservation.ReservationId)))
                    return current with {Result=LocalRaidSharedRuntimeStatus.Rejected,Reason="Shared admission work capacity is unavailable"};
            admission.Token.ThrowIfCancellationRequested();
            var reserved=current.Runtime is {Phase:LocalRaidSharedRuntimePhase.DebitPending}
                ?current:await _recruiting.ReserveRuntimeAsync(leader,Guid.NewGuid(),CancellationToken.None);
            if(reserved.Runtime is not {Phase:LocalRaidSharedRuntimePhase.DebitPending}||reserved.Reservation is not {} reservation)return reserved;
            if(reservation.Raid.Leader!=leader)
                return reserved with {Result=LocalRaidSharedRuntimeStatus.Rejected,Changed=false,Reason="Only the actual raid leader starts admission"};
            bool stopped;
            lock(_gate)
            {
                stopped=_disposal is not null;
                if(!stopped)
                {
                    if(!_operations.TryGetValue(reservation.ReservationId,out operation))
                    {operation=new(reservation);_operations.Add(reservation.ReservationId,operation);operation.Task=AdmitAsync(operation);}
                    else if(operation.Uncertain is not null&&operation.Task.IsCompleted){_=operation.Task.Exception;operation.Task=ResolveAsync(operation);}
                }
            }
            if(stopped)
                return reserved.Result==LocalRaidSharedRuntimeStatus.Reserved
                    ?await _recruiting.AbortRuntimeAsync(reservation.ReservationId,LocalRaidSharedAdmissionRollback.Uncommitted(reservation),CancellationToken.None)
                    :reserved with {Result=LocalRaidSharedRuntimeStatus.Rejected,Reason="Shared admission coordinator stopped"};
        }
        finally{_reservations.Release();}
        // A canceled socket request cannot cancel accepted admission/finalization.
        return await operation!.Task.WaitAsync(token);
    }
    private async Task<LocalRaidSharedRuntimeOutcome> AdmitAsync(Operation operation)
    {
        await Task.Yield();
        IPreparedLocalRaidSharedAdmissionWrite? write=null;bool commitStarted=false,finished=false;
        try
        {
            var reservation=operation.Reservation;
            var members=ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionMember>();
            foreach(var row in reservation.Raid.Members)
            {
                _stop.Token.ThrowIfCancellationRequested();var identity=row.Identity;
                if(!_recruiting.TryGetIdentity(identity.Session.Id,out var current)||current!=identity)
                    throw new LocalEntryLeaseException();
                var snapshot=identity.Session.Snapshot;
                var cachedAccount=snapshot.Get<LocalAccountSnapshot>();
                var account=cachedAccount is not null&&LocalEntryRules.Owns(cachedAccount,identity.OwnerGuid)
                    &&cachedAccount.Account==identity.Account&&cachedAccount.Epoch==identity.Epoch
                    &&cachedAccount.Selected?.Id==identity.Uid&&cachedAccount.Phase==LocalEntryPhase.TownReady
                    &&await _entries.IsLocalEntryCurrentAsync(cachedAccount,_stop.Token)
                    ?cachedAccount
                    :await _entries.ReadLocalEntryAsync(identity.OwnerGuid,identity.Epoch,_stop.Token);
                if(account.Account!=identity.Account||account.Selected?.Id!=identity.Uid||!LocalEntryRules.Owns(account,identity.OwnerGuid))
                    throw new LocalEntryLeaseException();
                var channel=snapshot.Get<LocalChannelState>()??throw new InvalidDataException("Shared admission has no actual waiting scene");
                var cachedAssets=snapshot.Get<LocalAssetsSnapshot>();
                var stock=await _assets.ReadAssetsAsync(account,cachedAssets?.BelongsTo(account)==true?cachedAssets:null,_stop.Token);
                members.Add(new(identity,account,stock,channel));
            }
            operation.Request=new(reservation.Raid,reservation.Parties,reservation.Lobby,reservation.Program,
                reservation.InitializationImage,members.ToImmutable());
            var plan=LocalRaidSharedAdmissionRules.Plan(operation.Request,_stop.Token);
            write=await _store.PrepareSharedRaidAdmissionAsync(plan,_stop.Token);
            _stop.Token.ThrowIfCancellationRequested();
            if(!_recruiting.Snapshot.Runtimes.TryGetValue(reservation.Raid.RaidId,out var runtime)
                ||runtime.Phase!=LocalRaidSharedRuntimePhase.DebitPending||!ReferenceEquals(runtime.Reservation,reservation)
                ||reservation.Raid.Members.Any(member=>!_recruiting.TryGetIdentity(member.Identity.Session.Id,out var actual)||actual!=member.Identity))
                throw new LocalEntryLeaseException();
            // Commit validates the full proof once before marking the boundary.
            // A rejected proof is still a known uncommitted preparation.
            var committed=LocalRaidSharedCommittedAdmission.Commit(plan,write,()=>commitStarted=true);
            var result=await _recruiting.FinalizeRuntimeAsync(reservation.ReservationId,committed,CancellationToken.None);
            if(result.Result is not (LocalRaidSharedRuntimeStatus.Activated or LocalRaidSharedRuntimeStatus.ActivationReplay))
                throw new InvalidOperationException("Committed shared admission needs explicit finalization recovery: "+result.Reason);
            finished=true;return result;
        }
        catch(LocalRaidSharedAdmissionRolledBackException rolledBack)
        {
            write?.Dispose();write=null;
            var result=await _recruiting.AbortRuntimeAsync(operation.Reservation.ReservationId,rolledBack.Proof,CancellationToken.None);
            finished=true;return result;
        }
        catch(Exception error) when(!commitStarted)
        {
            // Prepare has no COMMIT. Only a successful disposal permits release
            // of its exact reservation; a disposal fault is not rollback proof.
            write?.Dispose();write=null;
            var proof=LocalRaidSharedAdmissionRollback.Uncommitted(operation.Reservation);
            var aborted=await _recruiting.AbortRuntimeAsync(operation.Reservation.ReservationId,proof,CancellationToken.None);
            finished=true;return aborted with {Reason=error.Message};
        }
        catch(Exception error)
        {
            operation.Uncertain=error;
            // The original cause survives both disposal and any failed resolution.
            try{write?.Dispose();}catch(Exception) { }
            write=null;
            return await ResolveAsync(operation);
        }
        finally
        {
            write?.Dispose();
            if(finished)lock(_gate)_operations.Remove(operation.Reservation.ReservationId);
        }
    }
    private async Task<LocalRaidSharedRuntimeOutcome> ResolveAsync(Operation operation)
    {
        await Task.Yield();
        try
        {
            if(operation.Request is not {} request)throw new InvalidOperationException("Uncertain admission lacks its frozen request");
            var committed=await LocalRaidSharedCommittedAdmission.ResolveAsync(_store,request,CancellationToken.None);
            if(committed is null)throw new InvalidOperationException("The shared admission commit is unresolved");
            var finalized=await _recruiting.FinalizeRuntimeAsync(operation.Reservation.ReservationId,committed,CancellationToken.None);
            if(finalized.Result is not (LocalRaidSharedRuntimeStatus.Activated or LocalRaidSharedRuntimeStatus.ActivationReplay))
                throw new InvalidOperationException("The resolved shared admission was not finalized");
            lock(_gate)_operations.Remove(operation.Reservation.ReservationId);
            operation.Uncertain=null;return finalized;
        }
        catch(Exception) when(operation.Uncertain is not null)
        {
            ExceptionDispatchInfo.Capture(operation.Uncertain).Throw();throw;
        }
    }
    public async Task<bool> RecoverPendingAsync(CancellationToken token=default)
    {
        var attempts=new List<(Task<LocalRaidSharedRuntimeOutcome> Task,Exception Original)>();
        lock(_gate)
        {
            if(_disposal is not null)return false;
            long now=Environment.TickCount64;
            foreach(var operation in _operations.Values)
                if(operation.Uncertain is {} original&&operation.Task.IsCompleted&&now>=operation.NextRecovery)
                {
                    operation.NextRecovery=checked(now+1000);_=operation.Task.Exception;operation.Task=ResolveAsync(operation);
                    attempts.Add((operation.Task,original));
                }
        }
        bool changed=false;
        foreach(var attempt in attempts)
            try{var result=await attempt.Task.WaitAsync(token);changed|=result.Changed;}
            catch(Exception error)when(ReferenceEquals(error,attempt.Original))
            { /* The original failure remains retained. Absence is never rollback proof. */ }
        return changed;
    }
    public ValueTask DisposeAsync()
    {
        lock(_gate)return new(_disposal??=StopAsync());
    }
    private async Task StopAsync()
    {
        await Task.Yield();_stop.Cancel();Task[] pending;
        await _reservations.WaitAsync();
        try{lock(_gate)pending=_operations.Values.Select(operation=>(Task)operation.Task).ToArray();}
        finally{_reservations.Release();}
        try{await Task.WhenAll(pending);}finally{_stop.Dispose();_reservations.Dispose();}
    }
}
