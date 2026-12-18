using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class SessionCoordinationTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Session reservation preserves queue order and resumes ordinary commands", QueueOrder);
        yield return ("Opposite participant orders coordinate by stable session identity without deadlock", OppositeOrder);
        yield return ("Reservation cancellation before grant cannot leave a late barrier", CancelBeforeGrant);
        yield return ("Reservation cancellation after grant releases the barrier and rejects stale publication", CancelAfterGrant);
        yield return ("Session shutdown releases reservations and queued reservation waiters", Shutdown);
        yield return ("Old duplicate and consumed reservations cannot publish", InvalidReservations);
        yield return ("Coordinated materialization failure never commits or partially publishes", MaterializationFailure);
        yield return ("Coordinated cancellation is rechecked after materialization before commit", CancellationBeforeCommit);
        yield return ("Reservation cancellation is rechecked while coordinated gates are held", ReservationCancellationDuringMaterialization);
        yield return ("Reservation grant and cancellation races leave the owner queue usable", GrantCancellationRace);
        yield return ("Coordinated callback collection changes cannot retain queue barriers", CallbackCollectionChanges);
        yield return ("Coordinated confirmed rollback publishes nothing and resumes every owner", ConfirmedRollback);
        yield return ("Coordinated unknown commit retires every participant preserving the original exception", UnknownCommit);
    }

    private static async Task QueueOrder()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = Signal(); var release = Signal();
        await using var session = new GameSession(3, new Executor(async (command, _, token) =>
        {
            if (command.Name == "first") { entered.TrySetResult(); await release.Task.WaitAsync(token); }
            return new(command.Name);
        }));
        var first = session.SubmitAsync(new ObserveFrameCommand("first"), deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        var ahead = session.SubmitAsync(new ObserveFrameCommand("ahead"), deadline.Token);
        var pending = session.ReserveAsync(deadline.Token);
        var timing = new GameSession.CommandTiming();
        var later = session.SubmitAsync(new ObserveFrameCommand("later"), timing, deadline.Token);
        release.TrySetResult();
        await using var reservation = await pending;
        await Task.WhenAll(first, ahead);
        Check.True(ReferenceEquals(session, reservation.Session));
        Check.True(ReferenceEquals(session.Snapshot, reservation.Snapshot));
        Check.Equal(2L, reservation.Snapshot.ProcessedCommands);
        Check.Equal("ahead", reservation.Snapshot.LastCommand);
        Check.True(!later.IsCompleted, "Ordinary command crossed the reservation barrier");
        var results = SessionCoordination.Commit([reservation], [Changed("coordinated", 7)], () =>
        {
            Check.Equal(2L, session.Snapshot.ProcessedCommands);
            Check.True(session.Snapshot.Get<Marker>() == null);
        }, deadline.Token);
        Check.Equal(3L, results[0].ProcessedCommands);
        await later;
        Check.True(timing.OwnerQueueMilliseconds > 0 && timing.ExecuteMilliseconds >= 0);
        Check.True(timing.CommitMilliseconds is null && timing.StoragePrepareMilliseconds is null);
        Check.Equal(4L, session.Snapshot.ProcessedCommands);
        Check.Equal("later", session.Snapshot.LastCommand);
        Check.Equal(7, session.Snapshot.Get<Marker>()!.Value);
    }

    private static async Task OppositeOrder()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = new GameSession(4, new FoundationExecutor());
        await using var second = new GameSession(4, new FoundationExecutor());
        var start = Signal(); int commits = 0;
        async Task Run(GameSession[] participants)
        {
            await start.Task.WaitAsync(deadline.Token);
            var held = new List<SessionReservation>();
            try
            {
                foreach (var session in participants.OrderBy(s => s.Id))
                {
                    held.Add(await session.ReserveAsync(deadline.Token));
                    await Task.Yield();
                }
                SessionCoordination.Commit(held, held.Select(r => Changed("pair", (r.Snapshot.Get<Marker>()?.Value ?? 0) + 1)).ToArray(),
                    () => Interlocked.Increment(ref commits), deadline.Token);
            }
            finally { foreach (var reservation in held) await reservation.DisposeAsync(); }
        }
        var left = Run([first, second]); var right = Run([second, first]); start.TrySetResult();
        await Task.WhenAll(left, right);
        Check.Equal(2, commits);
        Check.Equal(2, first.Snapshot.Get<Marker>()!.Value);
        Check.Equal(2, second.Snapshot.Get<Marker>()!.Value);
    }

    private static async Task CancelBeforeGrant()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var entered = Signal(); var release = Signal();
        await using var session = new GameSession(2, new Executor(async (command, _, token) =>
        {
            entered.TrySetResult(); await release.Task.WaitAsync(token); return new(command.Name);
        }));
        var running = session.SubmitAsync(new ObserveFrameCommand("running"), deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        var pending = session.ReserveAsync(cancellation.Token); cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async () => await pending);
        release.TrySetResult(); await running;
        await session.SubmitAsync(new ObserveFrameCommand("after"), deadline.Token);
        await using var next = await session.ReserveAsync(deadline.Token);
        Check.Equal(2L, next.Snapshot.ProcessedCommands);
    }

    private static async Task CancelAfterGrant()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        await using var session = new GameSession(2, new FoundationExecutor());
        await using var held = await session.ReserveAsync(cancellation.Token);
        var after = session.SubmitAsync(new ObserveFrameCommand("after"), deadline.Token);
        cancellation.Cancel(); await after;
        int commits = 0;
        Check.Throws<InvalidOperationException>(() => SessionCoordination.Commit([held], [Changed("stale", 1)], () => commits++, deadline.Token));
        Check.Equal(0, commits); Check.True(session.Snapshot.Get<Marker>() == null);
        await held.DisposeAsync(); await held.DisposeAsync();
    }

    private static async Task Shutdown()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var session = new GameSession(1, new FoundationExecutor());
        await using var held = await session.ReserveAsync(deadline.Token);
        var waiter = session.ReserveAsync(deadline.Token);
        var queued = session.SubmitAsync(new ObserveFrameCommand("never"), deadline.Token);
        await session.DisposeAsync().AsTask().WaitAsync(deadline.Token);
        await Check.ThrowsAsync<OperationCanceledException>(async () => await waiter);
        await Check.ThrowsAsync<OperationCanceledException>(async () => await queued);
        Check.True(session.Completion.IsCompletedSuccessfully);
        Check.Equal(0L, session.Snapshot.ProcessedCommands);
        await session.DisposeAsync();
    }

    private static async Task InvalidReservations()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var session = new GameSession(3, new FoundationExecutor());
        var old = await session.ReserveAsync(deadline.Token); await old.DisposeAsync();
        await using var current = await session.ReserveAsync(deadline.Token);
        int commits = 0;
        Check.Throws<InvalidOperationException>(() => SessionCoordination.Commit([old], [Changed("old", 1)], () => commits++, deadline.Token));
        var after = session.SubmitAsync(new ObserveFrameCommand("after"), deadline.Token);
        Check.True(!after.IsCompleted, "Releasing an old reservation released the new holder");
        Check.Throws<ArgumentException>(() => SessionCoordination.Commit([current, current], [Changed("one", 1), Changed("two", 2)], () => commits++, deadline.Token));
        await after;
        await using var consumed = await session.ReserveAsync(deadline.Token);
        SessionCoordination.Commit([consumed], [Changed("once", 3)], () => commits++, deadline.Token);
        Check.Throws<InvalidOperationException>(() => SessionCoordination.Commit([consumed], [Changed("twice", 4)], () => commits++, deadline.Token));
        Check.Equal(1, commits); Check.Equal(3, session.Snapshot.Get<Marker>()!.Value);
    }

    private static async Task MaterializationFailure()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = new GameSession(2, new FoundationExecutor());
        await using var second = new GameSession(2, new FoundationExecutor());
        await using var one = await first.ReserveAsync(deadline.Token);
        await using var two = await second.ReserveAsync(deadline.Token);
        int commits = 0; var original = new InvalidDataException("materialization failed");
        try { SessionCoordination.Commit([one, two], [Changed("good", 1), new("bad", new FailingOutcome(original))], () => commits++, deadline.Token); throw new Exception("Expected materialization failure"); }
        catch (InvalidDataException error) { Check.True(ReferenceEquals(original, error)); }
        Check.Equal(0, commits);
        Check.True(ReferenceEquals(one.Snapshot, first.Snapshot) && ReferenceEquals(two.Snapshot, second.Snapshot));
        Check.True(first.UncertainCommit == null && second.UncertainCommit == null);
        await Task.WhenAll(first.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token), second.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token));
    }

    private static async Task CancellationBeforeCommit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        await using var session = new GameSession(2, new FoundationExecutor());
        await using var held = await session.ReserveAsync(deadline.Token);
        int commits = 0;
        Check.Throws<OperationCanceledException>(() => SessionCoordination.Commit([held], [new("cancel", new CancelOutcome(cancellation))], () => commits++, cancellation.Token));
        Check.Equal(0, commits); Check.True(ReferenceEquals(held.Snapshot, session.Snapshot));
        await session.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token);
    }

    private static async Task UnknownCommit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = new GameSession(2, new FoundationExecutor());
        await using var second = new GameSession(2, new FoundationExecutor());
        await using var one = await first.ReserveAsync(deadline.Token);
        await using var two = await second.ReserveAsync(deadline.Token);
        var queued = first.SubmitAsync(new ObserveFrameCommand("never"), deadline.Token);
        var original = new IOException("durable result unknown"); int commits = 0;
        try { SessionCoordination.Commit([one, two], [Changed("left", 1), Changed("right", 2)], () => { commits++; throw original; }, deadline.Token); throw new Exception("Expected commit failure"); }
        catch (IOException error) { Check.True(ReferenceEquals(original, error)); }
        Check.Equal(1, commits);
        foreach (var session in new[] { first, second })
        {
            Check.True(!session.Snapshot.Active && session.Snapshot.Get<Marker>() == null);
            Check.Equal(0L, session.Snapshot.ProcessedCommands);
            Check.True(ReferenceEquals(original, session.UncertainCommit!.Cause));
            Check.Equal(session.Id, session.UncertainCommit.SessionId);
            await session.Completion.WaitAsync(deadline.Token);
        }
        await Check.ThrowsAsync<OperationCanceledException>(async () => await queued);
    }

    private static async Task ReservationCancellationDuringMaterialization()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        await using var session = new GameSession(2, new FoundationExecutor());
        await using var held = await session.ReserveAsync(cancellation.Token);
        var cancelled = Signal(); int commits = 0;
        Task? cancellationTask = null;
        var outcome = new CallbackOutcome(() =>
        {
            // Cancellation has been requested, but its release callback cannot take the held owner gate.
            cancellationTask = Task.Run(() => cancellation.Cancel());
            Check.True(SpinWait.SpinUntil(() => cancellation.IsCancellationRequested, TimeSpan.FromSeconds(2)));
            cancelled.TrySetResult();
        });
        Check.Throws<OperationCanceledException>(() => SessionCoordination.Commit([held], [new("cancelled-reservation", outcome)], () => commits++, deadline.Token));
        await cancelled.Task.WaitAsync(deadline.Token); await cancellationTask!.WaitAsync(deadline.Token);
        Check.Equal(0, commits); Check.True(ReferenceEquals(held.Snapshot, session.Snapshot));
        await session.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token);
    }

    private static async Task GrantCancellationRace()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var session = new GameSession(1, new FoundationExecutor());
        for (int i = 0; i < 64; i++)
        {
            using var cancellation = new CancellationTokenSource();
            var pending = session.ReserveAsync(cancellation.Token);
            var cancelling = Task.Run(() => cancellation.Cancel());
            try { await using var held = await pending; }
            catch (OperationCanceledException) { }
            await cancelling;
            await session.SubmitAsync(new ObserveFrameCommand("after-race"), deadline.Token);
        }
        Check.Equal(64L, session.Snapshot.ProcessedCommands);
    }

    private static async Task CallbackCollectionChanges()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var session = new GameSession(1, new FoundationExecutor());
        await using var held = await session.ReserveAsync(deadline.Token);
        var participants = new List<SessionReservation> { held };
        SessionCoordination.Commit(participants, [Changed("committed", 1)], participants.Clear, deadline.Token);
        await session.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token);
        Check.Equal(2L, session.Snapshot.ProcessedCommands);
    }

    private static async Task ConfirmedRollback()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = new GameSession(2, new FoundationExecutor());
        await using var second = new GameSession(2, new FoundationExecutor());
        await using var one = await first.ReserveAsync(deadline.Token);
        await using var two = await second.ReserveAsync(deadline.Token);
        int commits = 0;
        var result = SessionCoordination.TryCommit([one, two], [Changed("left", 1), Changed("right", 2)], () => { commits++; return false; }, deadline.Token);
        Check.True(result == null); Check.Equal(1, commits);
        Check.True(ReferenceEquals(one.Snapshot, first.Snapshot) && ReferenceEquals(two.Snapshot, second.Snapshot));
        Check.True(first.UncertainCommit == null && second.UncertainCommit == null);
        await Task.WhenAll(first.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token), second.SubmitAsync(new ObserveFrameCommand("resume"), deadline.Token));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed record Marker(int Value) : IModuleState;
    private sealed record Outcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome { public string Status => "Applied"; }
    private static CommandEffect Changed(string name, int value) => new(name, new Outcome([new Marker(value)]));
    private sealed class FailingOutcome(Exception error) : IModuleOutcome
    {
        public string Status => "Never";
        public ImmutableArray<IModuleState> StateChanges => throw error;
    }
    private sealed class CancelOutcome(CancellationTokenSource cancellation) : IModuleOutcome
    {
        public string Status { get { cancellation.Cancel(); return "Never"; } }
        public ImmutableArray<IModuleState> StateChanges => [];
    }
    private sealed class CallbackOutcome(Action callback) : IModuleOutcome
    {
        public string Status { get { callback(); return "Never"; } }
        public ImmutableArray<IModuleState> StateChanges => [];
    }
    private sealed class Executor(Func<ObserveFrameCommand, CommandContext, CancellationToken, Task<CommandEffect>> execute) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => await execute((ObserveFrameCommand)command, context, token);
    }
}
