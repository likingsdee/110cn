using System.Threading.Channels;

namespace Serve100.Game;

/// <summary>A queue barrier owned by the original session. Disposal or cancellation resumes its worker.</summary>
public sealed class SessionReservation : IAsyncDisposable
{
    internal SessionReservation(GameSession session, SessionSnapshot snapshot, CancellationToken token)
    { Session = session; Snapshot = snapshot; Token = token; }

    public GameSession Session { get; }
    public SessionSnapshot Snapshot { get; }
    internal CancellationToken Token { get; }
    internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ValueTask DisposeAsync()
    {
        Session.ReleaseReservation(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Participants must be reserved outside owners in ascending Session.Id order.</summary>
public static class SessionCoordination
{
    /// <summary>Materializes every effect before one synchronous durable commit, then publishes under every owner gate.
    /// A thrown commit has an unknown result and retires every participant. Known failures must be resolved before calling.
    /// All reservations are released on success, rejection, cancellation or exception.</summary>
    public static IReadOnlyList<SessionResult> Commit(IReadOnlyList<SessionReservation> reservations,
        IReadOnlyList<CommandEffect> effects, Action commit, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        return TryCommit(reservations, effects, () => { commit(); return true; }, token)!;
    }

    /// <summary>A false result confirms complete rollback and publishes nothing. Exceptions remain uncertain commits.</summary>
    public static IReadOnlyList<SessionResult>? TryCommit(IReadOnlyList<SessionReservation> reservations,
        IReadOnlyList<CommandEffect> effects, Func<bool> commit, CancellationToken token = default)
        => GameSession.CommitReservations(reservations, effects, commit, token);
}

public sealed partial class GameSession
{
    private SessionReservation? _reservation;

    /// <summary>Queues a reservation behind existing commands. Retain and dispose it with the caller's operation lifetime.</summary>
    public async Task<SessionReservation> ReserveAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) if (!_state.Active) throw new OperationCanceledException("Session closed");
        var completion = new TaskCompletionSource<SessionReservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await _commands.Writer.WriteAsync(new PendingReservation(cancellationToken, completion), linked.Token);
            var reservation = await completion.Task.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return reservation;
        }
        catch (Exception error)
        {
            // Either prevent a late grant, or release the grant that won the cancellation race.
            completion.TrySetCanceled();
            if (completion.Task.IsCompletedSuccessfully) await completion.Task.Result.DisposeAsync();
            if (error is ChannelClosedException) throw new OperationCanceledException("Session closed");
            throw;
        }
    }

    private async Task HoldReservationAsync(PendingReservation pending)
    {
        SessionReservation? reservation = null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(pending.Token, _lifetime.Token);
        try
        {
            lock (_gate)
            {
                if (!_state.Active || linked.IsCancellationRequested) throw new OperationCanceledException(linked.Token);
                reservation = new(this, _state, pending.Token);
                _reservation = reservation;
            }
            using var registration = linked.Token.Register(() => ReleaseReservation(reservation));
            if (!pending.Completion.TrySetResult(reservation)) ReleaseReservation(reservation);
            await reservation.Released.Task;
        }
        catch (OperationCanceledException) { pending.Cancel(); }
        catch (Exception error) { pending.Completion.TrySetException(error); }
        finally { if (reservation != null) ReleaseReservation(reservation); }
    }

    internal void ReleaseReservation(SessionReservation reservation)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_reservation, reservation)) _reservation = null;
            reservation.Released.TrySetResult();
        }
    }

    private void ValidateReservation(SessionReservation reservation)
    {
        if (!_state.Active) throw new OperationCanceledException("Session closed");
        if (!ReferenceEquals(_reservation, reservation) || reservation.Released.Task.IsCompleted
            || !ReferenceEquals(_state, reservation.Snapshot))
            throw new InvalidOperationException("Session reservation is no longer current");
        reservation.Token.ThrowIfCancellationRequested();
    }

    internal static IReadOnlyList<SessionResult>? CommitReservations(IReadOnlyList<SessionReservation> reservations,
        IReadOnlyList<CommandEffect> effects, Func<bool> commit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(reservations);
        SessionReservation[] participants = [];
        GameSession[] locked = [];
        int acquired = 0;
        try
        {
            participants = reservations.ToArray();
            ArgumentNullException.ThrowIfNull(effects); ArgumentNullException.ThrowIfNull(commit);
            if (participants.Length == 0 || participants.Length != effects.Count)
                throw new ArgumentException("Each participant requires exactly one publication");
            if (participants.Any(r => r == null) || participants.Select(r => r.Session).Distinct().Count() != participants.Length)
                throw new ArgumentException("Coordinated participants must be distinct sessions", nameof(reservations));
            // Freeze caller collections before invoking publication getters or the durable callback.
            var publications = effects.ToArray();
            locked = participants.Select(r => r.Session).OrderBy(s => s.Id).ToArray();
            foreach (var session in locked) { Monitor.Enter(session._gate); acquired++; }
            token.ThrowIfCancellationRequested();
            foreach (var reservation in participants) reservation.Session.ValidateReservation(reservation);
            var prepared = new (SessionSnapshot State, SessionResult Result)[participants.Length];
            for (int i = 0; i < participants.Length; i++)
            {
                var session = participants[i].Session;
                prepared[i] = session.Materialize(publications[i], checked(session._state.ProcessedCommands + 1), allowChanges: true);
            }
            // Getters may throw, cancel, or reenter the owner. Recheck the exact frozen state immediately before COMMIT.
            token.ThrowIfCancellationRequested();
            foreach (var reservation in participants) reservation.Session.ValidateReservation(reservation);
            var results = prepared.Select(p => p.Result).ToArray();
            try { if (!commit()) return null; }
            catch (Exception error)
            {
                for (int i = 0; i < participants.Length; i++)
                {
                    var session = participants[i].Session;
                    session._uncertainCommit = new(session.Id, new ObserveFrameCommand(publications[i].Name), publications[i].Name, error);
                }
                foreach (var session in locked) session.Cancel();
                throw;
            }
            for (int i = 0; i < participants.Length; i++) Volatile.Write(ref participants[i].Session._state,prepared[i].State);
            return results;
        }
        finally
        {
            for (int i = acquired - 1; i >= 0; i--) Monitor.Exit(locked[i]._gate);
            foreach (var reservation in participants) if (reservation != null) reservation.Session.ReleaseReservation(reservation);
        }
    }
}
