using System.Threading.Channels;
using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

/// <summary>The only owner of this session's state. Executors return effects, never mutable state.</summary>
public sealed partial class GameSession : IAsyncDisposable
{
    // The caller reads these stages only after successful command completion.
    public sealed class CommandTiming
    {
        public double OwnerQueueMilliseconds { get; internal set; }
        public double ExecuteMilliseconds { get; internal set; }
        public double? StoragePrepareMilliseconds { get; internal set; }
        public double? CommitMilliseconds { get; internal set; }
    }

    private abstract record Pending(CancellationToken Token)
    {
        public abstract void Cancel();
    }
    private sealed record PendingCommand(SessionCommand Command, CancellationToken Token, TaskCompletionSource<SessionResult> Completion,
        CommandTiming? Timing, long SubmittedAt) : Pending(Token)
    {
        public override void Cancel() => Completion.TrySetCanceled();
    }
    private sealed record PendingReservation(CancellationToken Token, TaskCompletionSource<SessionReservation> Completion) : Pending(Token)
    {
        public override void Cancel() => Completion.TrySetCanceled();
    }
    private readonly object _gate = new();
    private readonly Channel<Pending> _commands;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ICommandExecutor _executor;
    private readonly Task _worker;
    private SessionSnapshot _state = new(true, 0, null);
    private Task? _disposeTask;
    private CommitUncertainty? _uncertainCommit;
    public Guid Id { get; } = Guid.NewGuid();
    public GameSession(int queueCapacity, ICommandExecutor executor)
    {
        if (queueCapacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(queueCapacity));
        _executor = executor;
        _commands = Channel.CreateBounded<Pending>(new BoundedChannelOptions(queueCapacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        _worker = ProcessAsync();
    }
    // Immutable snapshots must not acquire another owner's commit gate while
    // a shared raid is validating player fences from its own serial owner.
    public SessionSnapshot Snapshot => Volatile.Read(ref _state);
    public Task Completion => _worker;
    public CommitUncertainty? UncertainCommit { get { lock(_gate) return _uncertainCommit; } }
    public int QueuedCommands => _commands.Reader.Count;
    public Task<SessionResult> SubmitAsync(SessionCommand command, CancellationToken cancellationToken = default)
        => SubmitAsync(command, null, cancellationToken);

    public async Task<SessionResult> SubmitAsync(SessionCommand command, CommandTiming? timing, CancellationToken cancellationToken)
    {
        long submittedAt = timing is null ? 0 : Stopwatch.GetTimestamp();
        lock (_gate) if (!_state.Active) throw new OperationCanceledException("Session closed");
        var completion = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await _commands.Writer.WriteAsync(new PendingCommand(command, cancellationToken, completion, timing, submittedAt), linked.Token);
            return await completion.Task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (completion.Task.IsCompletedSuccessfully || completion.Task.IsFaulted)
        {
            // The owner publishes its outcome before retirement can cancel the linked wait.
            // Waiting for it may still race because task continuations run asynchronously.
            return await completion.Task;
        }
        catch (ChannelClosedException) { throw new OperationCanceledException("Session closed"); }
    }

    private async Task ProcessAsync()
    {
        try
        {
            await foreach (var next in _commands.Reader.ReadAllAsync(_lifetime.Token))
            {
                if (next is PendingReservation reservation)
                {
                    await HoldReservationAsync(reservation);
                    continue;
                }
                var pending = (PendingCommand)next;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(pending.Token, _lifetime.Token);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    long startedAt = 0;
                    if (pending.Timing is { } timing)
                    {
                        startedAt = Stopwatch.GetTimestamp();
                        timing.OwnerQueueMilliseconds = Stopwatch.GetElapsedTime(pending.SubmittedAt, startedAt).TotalMilliseconds;
                    }
                    CommandEffect effect = await _executor.ExecuteAsync(pending.Command, new(Id,Snapshot) { Timing=pending.Timing }, linked.Token);
                    if (pending.Timing is { } execution)
                        execution.ExecuteMilliseconds = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                    using var prepared = effect.Prepared;
                    lock (_gate)
                    {
                        // Closing invalidates state before cancellation: late effects cannot commit.
                        if (!_state.Active || linked.IsCancellationRequested) throw new OperationCanceledException(linked.Token);
                        long processed = checked(_state.ProcessedCommands + 1);
                        // Validate getters, types and allocate the entire snapshot/result BEFORE COMMIT.
                        var publication = Materialize(prepared?.Success ?? effect, processed, allowChanges:true);
                        if(prepared!=null)
                        {
                            CommandEffect? failure;
                            try
                            {
                                long commitStartedAt = pending.Timing is null ? 0 : Stopwatch.GetTimestamp();
                                failure = prepared.Commit();
                                if (pending.Timing is { } commit)
                                    commit.CommitMilliseconds = Stopwatch.GetElapsedTime(commitStartedAt).TotalMilliseconds;
                            }
                            catch(Exception ex)
                            {
                                // Publish the retired owner before waking the failed request. Set its
                                // original exception before canceling linked waits for the other callers.
                                _uncertainCommit=new(Id,pending.Command,effect.Name,ex);
                                CloseAdmission();
                                pending.Completion.TrySetException(ex);
                                _lifetime.Cancel();throw;
                            }
                            if(failure!=null)
                            {
                                try {publication=Materialize(failure,processed,allowChanges:false);}
                                catch {Cancel();throw;}
                            }
                        }
                        // One reference publication; no module getters or snapshot construction after success.
                        Volatile.Write(ref _state,publication.State);
                        pending.Completion.TrySetResult(publication.Result);
                    }
                }
                catch (OperationCanceledException) { pending.Completion.TrySetCanceled(); }
                catch (Exception ex) { pending.Completion.TrySetException(ex); }
            }
        }
        catch (OperationCanceledException) { }
        finally { while (_commands.Reader.TryRead(out var pending)) pending.Cancel(); }
    }
    private (SessionSnapshot State,SessionResult Result) Materialize(CommandEffect effect,long processed,bool allowChanges)
    {
        if(effect.Prepared!=null)throw new InvalidOperationException("Publication cannot contain a nested prepared transaction");
        var changes=effect.Outcome?.StateChanges ?? ImmutableArray<IModuleState>.Empty;
        if(!allowChanges && !changes.IsDefaultOrEmpty)throw new InvalidOperationException("Failed commit cannot publish state changes");
        var modules=_state.Modules ?? ImmutableDictionary<Type,IModuleState>.Empty;
        var types=new HashSet<Type>();
        if(!changes.IsDefaultOrEmpty)
            foreach(var next in changes)
            {
                if(next==null || !types.Add(next.GetType()))throw new InvalidOperationException("Publication contains null or duplicate state types");
                modules=modules.SetItem(next.GetType(),next);
            }
        if(allowChanges)modules=LocalCrystalCycleRules.ResetOnSceneChange(_state,modules,types);
        string status=effect.Outcome?.Status ?? "ObservedOnly";
        return (new(true,processed,effect.Name,modules),new(status,processed,effect.Outcome));
    }
    private void CloseAdmission()
    {
        Volatile.Write(ref _state,_state with {Active=false});
        _commands.Writer.TryComplete();
    }
    public void Cancel()
    {
        lock (_gate)
        {
            if (!_state.Active) return;
            CloseAdmission();
            _lifetime.Cancel();
        }
    }
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource? completion=null;Task task;
        lock(_gate)
        {
            if(_disposeTask==null){completion=new(TaskCreationOptions.RunContinuationsAsynchronously);_disposeTask=completion.Task;}
            task=_disposeTask;
        }
        if(completion!=null)_=CompleteDisposeAsync(completion);
        return new(task);
    }
    private async Task CompleteDisposeAsync(TaskCompletionSource completion)
    {
        try {Cancel();await _worker;_lifetime.Dispose();completion.TrySetResult();}
        catch(Exception ex){completion.TrySetException(ex);}
    }
}
