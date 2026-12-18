using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class SocialDeliveryTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Social delivery retires only a saturated receiver and promptly enqueues the healthy batch", SaturatedReceiver);
        yield return ("Social delivery retains every ACK and notification in one ordered batch", CompleteBatch);
        yield return ("Social delivery guards owner epoch and selected identity without dropping same owner revisions", IdentityGuard);
        yield return ("Social delivery accepts unselected owners and rejects their obsolete selection messages", UnselectedIdentity);
        yield return ("Social delivery fallback preserves explicit cancellation and IO exceptions", OriginalFailures);
        yield return ("Social delivery fallback propagates caller cancellation without retiring the receiver", CallerCancellation);
        yield return ("Social delivery fallback deadline cancels only its receiver and stops the actual send", ReceiverDeadline);
        yield return ("Social delivery materializes the full batch before enqueueing any required frame", MaterializeBatch);
    }

    private static async Task SaturatedReceiver()
    {
        await using var bad = await Session("cloud:1"); await using var healthy = await Session("cloud:2");
        int badCalls = 0, healthyCalls = 0;
        var badContext = Context(bad) with { TrySendProjection = (frames, guard, sent) => { badCalls++; Check.True(guard()); bad.Cancel(); return false; } };
        var healthyContext = Context(healthy) with { TrySendProjection = (frames, guard, sent) => { healthyCalls++; Check.True(guard()); sent(); return true; } };
        var badSend = LocalSocialDelivery.SendFramesAsync(badContext, [new byte[] { 1 }], default);
        Check.True(badSend.IsCompletedSuccessfully, "A full receiver queue must not await its socket"); await badSend;
        var healthySend = LocalSocialDelivery.SendFramesAsync(healthyContext, [new byte[] { 2 }], default);
        Check.True(healthySend.IsCompletedSuccessfully); await healthySend;
        Check.Equal(1, badCalls); Check.Equal(1, healthyCalls);
        Check.True(!bad.Snapshot.Active && healthy.Snapshot.Active);
    }

    private static async Task CompleteBatch()
    {
        await using var session = await Session("cloud:1");
        byte[] ack = [1], bag = [13], alarm = [99]; int batches = 0;
        var context = Context(session) with
        {
            TrySendProjection = (frames, guard, sent) =>
            {
                Check.True(guard()); batches++; Check.Equal(3, frames.Count);
                Check.True(ReferenceEquals(ack, frames[0]) && ReferenceEquals(bag, frames[1]) && ReferenceEquals(alarm, frames[2]));
                sent(); return true;
            }
        };
        long before = session.Snapshot.ProcessedCommands;
        await LocalSocialDelivery.SendFramesAsync(context, [ack, bag, alarm], default);
        await LocalSocialDelivery.SendFramesAsync(context, [ack, bag, alarm], default);
        Check.Equal(2, batches); Check.Equal(before, session.Snapshot.ProcessedCommands);
    }

    private static async Task IdentityGuard()
    {
        await using var session = await Session("cloud:1"); Func<bool>? guard = null;
        var context = Context(session) with { TrySendProjection = (frames, current, sent) => { guard = current; return true; } };
        await LocalSocialDelivery.SendFramesAsync(context, [new byte[] { 1 }], default); Check.True(guard!());
        var initial = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var revised = initial.Selected! with { Revision = 1, X = 99 };
        await session.SubmitAsync(new Publish(initial with { Characters = [revised, initial.Characters[1]], Selected = revised }));
        Check.True(guard(), "A necessary ACK was dropped merely because this owner's revision changed");
        await session.SubmitAsync(new Publish(initial with { Selected = initial.Characters[1] })); Check.True(!guard());
        await session.SubmitAsync(new Publish(initial with { Epoch = initial.Epoch + 1 })); Check.True(!guard());
        await session.SubmitAsync(new Publish(initial with { OwnerGuid = Guid.NewGuid() })); Check.True(!guard());
        await session.SubmitAsync(new Publish(initial with { Account = "cloud:9" })); Check.True(!guard());
        await session.SubmitAsync(new Publish(initial)); Check.True(guard()); session.Cancel(); Check.True(!guard());
    }

    private static async Task UnselectedIdentity()
    {
        await using var session = await Session("cloud:1", selected: false); Func<bool>? guard = null;
        var context = Context(session) with { TrySendProjection = (frames, current, sent) => { guard = current; return true; } };
        await LocalSocialDelivery.SendFramesAsync(context, [new byte[] { 1 }], default); Check.True(guard!());
        var account = session.Snapshot.Get<LocalAccountSnapshot>()!;
        await session.SubmitAsync(new Publish(account with { Selected = account.Characters[0], Phase = LocalEntryPhase.TownReady }));
        Check.True(!guard());
    }

    private static async Task OriginalFailures()
    {
        await using var session = await Session("cloud:1");
        var cancelled = new OperationCanceledException("explicit sender cancellation");
        var io = new IOException("explicit socket failure");
        foreach (var original in new Exception[] { cancelled, io })
        {
            var context = Context(session) with { SendAsync = (_, _) => throw original };
            try { await LocalSocialDelivery.SendFramesAsync(context, [new byte[] { 1 }], default); throw new Exception("Expected original send failure"); }
            catch (Exception error) when (ReferenceEquals(error, original)) { Check.True(true); }
            Check.True(session.Snapshot.Active);
        }
    }

    private static async Task CallerCancellation()
    {
        await using var session = await Session("cloud:1");
        using var cancellation = new CancellationTokenSource(); var entered = Signal(); var exited = Signal();
        var context = Context(session) with { SendAsync = async (_, token) => { entered.TrySetResult(); try { await Task.Delay(Timeout.Infinite, token); } finally { exited.TrySetResult(); } } };
        var pending = LocalSocialDelivery.SendFramesAsync(context, [new byte[] { 1 }], cancellation.Token).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2)); cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async () => await pending);
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(2)); Check.True(session.Snapshot.Active);
    }

    private static async Task ReceiverDeadline()
    {
        await using var bad = await Session("cloud:1"); await using var healthy = await Session("cloud:2");
        var exited = Signal(); int attempted = 0;
        var context = Context(bad) with { SendAsync = async (_, token) => { attempted++; try { await Task.Delay(Timeout.Infinite, token); } finally { exited.TrySetResult(); } } };
        await LocalSocialDelivery.SendFramesAsync(context, [new byte[] { 1 }, new byte[] { 2 }], default, TimeSpan.FromMilliseconds(30));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check.Equal(1, attempted); Check.True(!bad.Snapshot.Active && healthy.Snapshot.Active);
    }

    private static async Task MaterializeBatch()
    {
        await using var session = await Session("cloud:1"); int calls = 0;
        var context = Context(session) with { TrySendProjection = (_, _, _) => { calls++; return true; } };
        IEnumerable<byte[]> Faulty()
        { yield return [1]; throw new InvalidDataException("missing required tail frame"); }
        await Check.ThrowsAsync<InvalidDataException>(async () => await LocalSocialDelivery.SendFramesAsync(context, Faulty(), default));
        Check.Equal(0, calls); Check.True(session.Snapshot.Active);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static RouteContext Context(GameSession session) => new(session,
        (_, _) => throw new InvalidOperationException("The nonblocking transport endpoint was bypassed"), (_, _) => ValueTask.CompletedTask);
    private static async Task<GameSession> Session(string account, bool selected = true)
    {
        var session = new GameSession(4, new Executor());
        var first = new LocalCharacter(1, 0, "DeliveryOne", 0, 5, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 1, 1, 0, 0, new string('A', 64));
        var second = first with { Id = 2, Name = "DeliveryTwo", StorageSlot = 1 };
        await session.SubmitAsync(new Publish(new(account, session.Id, 1, selected ? LocalEntryPhase.TownReady : LocalEntryPhase.CharacterList, [first, second], selected ? first : null)));
        return session;
    }
    private sealed record Publish(LocalAccountSnapshot Account) : SessionCommand;
    private sealed record Outcome(LocalAccountSnapshot Account) : IModuleOutcome
    {
        public string Status => "Published";
        public ImmutableArray<IModuleState> StateChanges => [Account];
    }
    private sealed class Executor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(new CommandEffect("Publish", new Outcome(((Publish)command).Account)));
    }
}
