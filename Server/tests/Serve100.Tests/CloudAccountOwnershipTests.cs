using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using System.Collections;
using System.Reflection;

namespace Serve100.Tests;

internal static class CloudAccountOwnershipTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Cloud accounts retain their authenticated owner identity", CloudOwner);
        yield return ("Cloud account admissions keep distinct simultaneous owners", DistinctOwners);
        yield return ("Cloud account takeover waits its owner and preserves other accounts and replacement cleanup", AccountTakeover);
        yield return ("Cloud account opening failures and cancellation release bounded admission entries", AdmissionCleanup);
        yield return ("Cloud executor rejects a storage snapshot belonging to another account", CrossAccountRead);
        yield return ("Cloud login rejects a proposed account mismatch before commit", CrossAccountPrepared);
        yield return ("Legacy entry stores retain local-only default admission", LegacyStoreAdmission);
        yield return ("Production lifecycle supports three independently owned cloud account clocks", CloudLifecycleCapacity);
        yield return ("Production lifecycle preserves local capacity defaults and rejects invalid bounds", LifecycleCapacityBounds);
    }

    private static Task CloudOwner()
    {
        Guid owner = Guid.NewGuid();
        var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.Authenticated, [], null);
        if (!LocalEntryRules.Owns(account, owner))
            throw new InvalidOperationException("A canonical authenticated cloud account must own its session.");
        foreach (string identity in new[] { "local", "cloud:1", "cloud:4294967295" })
            Check(LocalAccountIdentity.IsValid(identity), "Valid account identity was rejected.");
        foreach (string? identity in new[] { null, "", "cloud:0", "cloud:01", "cloud:+1", "cloud:1 ", "cloud:4294967296", "Cloud:1", "player" })
            Check(!LocalAccountIdentity.IsValid(identity), "Invalid account identity was accepted.");
        Check(!LocalEntryRules.Owns(account, Guid.NewGuid()), "A different session cannot own the account.");
        Check(!LocalEntryRules.Owns(account with { Epoch = 0 }, owner), "An uncommitted lease cannot own the account.");
        Check(!LocalEntryRules.Owns(account with { OwnerGuid = Guid.Empty }, Guid.Empty), "An empty session identity cannot own an account.");
        return Task.CompletedTask;
    }

    private static async Task DistinctOwners()
    {
        var store = new MemoryEntryStore();
        using var module = Module(store);
        await using var first = Session(store);
        await using var second = Session(store);
        try
        {
            await Task.WhenAll(Open(module, first, "cloud:1"), Open(module, second, "cloud:2")).WaitAsync(Deadline);
            Check(first.Snapshot.Active && second.Snapshot.Active, "Opening another account retired an unrelated owner.");
            Check(first.Snapshot.Get<LocalAccountSnapshot>()?.Account == "cloud:1", "First session identity changed.");
            Check(second.Snapshot.Get<LocalAccountSnapshot>()?.Account == "cloud:2", "Second session identity changed.");
        }
        finally { await Close(module, first, second); }
        Check(TrackedAccounts(module) == 0, "Closed account gates were retained.");
    }

    private static async Task AccountTakeover()
    {
        var store = new MemoryEntryStore();
        var held = new HeldExecutor(new LocalEntryExecutor(store, new EmptyTemplates()));
        using var module = Module(store);
        await using var first = new GameSession(8, held);
        await using var replacement = Session(store);
        await using var independent = Session(store);
        await using var following = Session(store);
        Task? heldRequest = null;
        try
        {
            await Open(module, first, "cloud:1").WaitAsync(Deadline);
            heldRequest = first.SubmitAsync(new HoldCommand());
            await held.Started.Task.WaitAsync(Deadline);
            var replacing = Open(module, replacement, "cloud:1");
            await held.Canceled.Task.WaitAsync(Deadline);
            await Open(module, independent, "cloud:2").WaitAsync(Deadline);
            Check(!replacing.IsCompleted, "Replacement did not wait for its retired business owner.");
            Check(independent.Snapshot.Active, "An account takeover blocked an unrelated account.");
            held.Release.TrySetResult();
            await replacing.WaitAsync(Deadline);
            await ExpectCanceled(heldRequest);
            await module.ClosedAsync(TransportKind.Game, first);
            await Open(module, following, "cloud:1").WaitAsync(Deadline);
            Check(!replacement.Snapshot.Active && following.Snapshot.Active, "Stale cleanup removed the replacement admission.");
            Check(independent.Snapshot.Active, "A following takeover retired an unrelated owner.");
        }
        finally
        {
            held.Release.TrySetResult();
            if (heldRequest != null) await ExpectCanceled(heldRequest);
            await Close(module, first, replacement, independent, following);
        }
        Check(TrackedAccounts(module) == 0, "Takeover account gates were retained after cleanup.");
    }

    private static async Task AdmissionCleanup()
    {
        var store = new MemoryEntryStore { RejectNextLogin = true };
        using var module = Module(store);
        await using var failed = Session(store);
        try { await Open(module, failed, "cloud:3").WaitAsync(Deadline); throw new InvalidOperationException("Expected failed login."); }
        catch (IOException) { }
        await Close(module, failed);
        Check(TrackedAccounts(module) == 0, "Opening failure retained an account gate.");

        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var first = Session(store);
        await using var canceled = Session(store);
        using var stop = new CancellationTokenSource();
        var opening = module.OpenedAsync(TransportKind.Game,
            new(first, async (_, token) => { sending.TrySetResult(); await release.Task.WaitAsync(token); }, (_, _) => ValueTask.CompletedTask)
                { AuthenticatedAccount = "cloud:4" }, CancellationToken.None).AsTask();
        try
        {
            await sending.Task.WaitAsync(Deadline);
            var waiting = module.OpenedAsync(TransportKind.Game, Context(canceled, "cloud:4"), stop.Token).AsTask();
            stop.Cancel();
            await ExpectCanceled(waiting);
            var closing = module.ClosedAsync(TransportKind.Game, canceled).AsTask();
            release.TrySetResult();
            await opening.WaitAsync(Deadline);
            await closing.WaitAsync(Deadline);
            Check(first.Snapshot.Active, "Canceling a queued admission retired the active owner.");
        }
        finally
        {
            release.TrySetResult();
            await opening.WaitAsync(Deadline);
            await Close(module, first, canceled);
        }
        Check(TrackedAccounts(module) == 0, "A canceled queued admission retained an account gate.");
    }

    private static async Task CrossAccountRead()
    {
        var store = new MemoryEntryStore();
        await using var session = Session(store);
        await session.SubmitAsync(new LocalLoginCommand(Account: "cloud:1"));
        store.SubstituteReadAccount = "cloud:2";
        var result = await session.SubmitAsync(new LocalHeartbeatCommand());
        Check(result.Status == LocalEntryStatus.LeaseLost.ToString(), "An account mismatch passed the session read fence.");
    }

    private static async Task CrossAccountPrepared()
    {
        var store = new MemoryEntryStore { SubstitutePreparedAccount = "cloud:2" };
        await using var session = Session(store);
        try
        {
            await session.SubmitAsync(new LocalLoginCommand(Account: "cloud:1"));
            throw new InvalidOperationException("Expected a mismatched account lease rejection.");
        }
        catch (LocalEntryLeaseException) { }
        Check(store.Commits == 0 && session.Snapshot.Get<LocalAccountSnapshot>() == null,
            "A mismatched account was committed or published.");
    }

    private static async Task LegacyStoreAdmission()
    {
        ILocalEntryStore store = new LegacyEntryStore();
        try
        {
            await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:1", CancellationToken.None);
            throw new InvalidOperationException("A legacy store accepted a cloud login.");
        }
        catch (NotSupportedException) { }
        using var local = await store.PrepareLoginAsync(Guid.NewGuid(), "local", CancellationToken.None);
        Check(local.Proposed.Account == "local", "Local legacy admission changed identity.");
    }

    private static async Task CloudLifecycleCapacity()
    {
        var store = new MemoryEntryStore();
        using var module = Module(store);
        var lifecycle = new LocalDeathLifecycle(module, maximumConnections: 3);
        await using var first = Session(store);
        await using var second = Session(store);
        await using var third = Session(store);
        var sessions = new[] { first, second, third };
        try
        {
            for (int index = 0; index < sessions.Length; index++)
                await lifecycle.OpenedAsync(TransportKind.Game, Context(sessions[index], "cloud:" + (index + 1)), CancellationToken.None)
                    .AsTask().WaitAsync(Deadline);
            Check(sessions.All(session => session.Snapshot.Active), "The production lifecycle retired an unrelated account.");
        }
        finally
        {
            foreach (var session in sessions)
            {
                session.Cancel();
                await session.Completion.WaitAsync(Deadline);
                await lifecycle.ClosedAsync(TransportKind.Game, session).AsTask().WaitAsync(Deadline);
            }
        }
        Check(TrackedAccounts(module) == 0, "Production lifecycle retained account admissions after all clocks stopped.");
    }

    private static async Task LifecycleCapacityBounds()
    {
        var store = new MemoryEntryStore();
        using var module = Module(store);
        foreach (int invalid in new[] { 0, 129 })
        {
            try
            {
                _ = new LocalDeathLifecycle(module, maximumConnections: invalid);
                throw new InvalidOperationException("An invalid lifecycle clock capacity was accepted.");
            }
            catch (ArgumentOutOfRangeException) { }
        }
        var lifecycle = new LocalDeathLifecycle(module);
        await using var first = Session(store);
        await using var second = Session(store);
        await using var third = Session(store);
        var sessions = new[] { first, second, third };
        try
        {
            await lifecycle.OpenedAsync(TransportKind.Game, Context(first, "cloud:1"), CancellationToken.None);
            await lifecycle.OpenedAsync(TransportKind.Game, Context(second, "cloud:2"), CancellationToken.None);
            bool rejected = false;
            try { await lifecycle.OpenedAsync(TransportKind.Game, Context(third, "cloud:3"), CancellationToken.None); }
            catch (InvalidOperationException error) when (error.Message == "Death clock admission capacity exceeded") { rejected = true; }
            Check(rejected, "The default local lifecycle clock limit changed.");
        }
        finally
        {
            foreach (var session in sessions)
            {
                session.Cancel();
                await session.Completion.WaitAsync(Deadline);
                await lifecycle.ClosedAsync(TransportKind.Game, session).AsTask().WaitAsync(Deadline);
            }
        }
        Check(TrackedAccounts(module) == 0, "A capacity rejection retained an account admission.");
    }

    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static LocalEntryModule Module(ILocalEntryStore store) => new(store, [], () => 10019);
    private static GameSession Session(ILocalEntryStore store) => new(8, new LocalEntryExecutor(store, new EmptyTemplates()));
    private static RouteContext Context(GameSession session, string account) =>
        new(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask) { AuthenticatedAccount = account };
    private static Task Open(LocalEntryModule module, GameSession session, string account) =>
        module.OpenedAsync(TransportKind.Game, Context(session, account), CancellationToken.None).AsTask();
    private static async Task Close(LocalEntryModule module, params GameSession[] sessions)
    {
        foreach (var session in sessions)
        {
            session.Cancel();
            await session.Completion.WaitAsync(Deadline);
            await module.ClosedAsync(TransportKind.Game, session).AsTask().WaitAsync(Deadline);
        }
    }
    private static async Task ExpectCanceled(Task task)
    {
        try { await task.WaitAsync(Deadline); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Expected the retired or canceled request to terminate.");
    }
    private static int TrackedAccounts(LocalEntryModule module) =>
        ((IDictionary)typeof(LocalEntryModule).GetField("_admissions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(module)!).Count;

    private sealed class EmptyTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job) => null;
    }
    private sealed record HoldCommand : SessionCommand;
    private sealed class HeldExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is not HoldCommand) return await inner.ExecuteAsync(command, context, token);
            using var registration = token.Register(() => Canceled.TrySetResult());
            Started.TrySetResult();
            await Release.Task;
            token.ThrowIfCancellationRequested();
            return new("Held");
        }
    }
    private class LegacyEntryStore : ILocalEntryStore
    {
        public virtual ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) =>
            ValueTask.FromResult<IPreparedLocalEntryWrite>(new MemoryWrite(new("local", owner, 1, LocalEntryPhase.Authenticated, [], null), () => { }));
        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public virtual Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token) => throw new NotSupportedException();
        public virtual Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class MemoryEntryStore : LegacyEntryStore, ILocalEntryStore
    {
        private readonly object sync = new();
        private readonly Dictionary<string, LocalAccountSnapshot> accounts = new(StringComparer.Ordinal);
        public bool RejectNextLogin;
        public string? SubstituteReadAccount;
        public string? SubstitutePreparedAccount;
        public int Commits;
        public override ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) =>
            PrepareLoginAsync(owner, "local", token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, string account, CancellationToken token)
        {
            lock (sync)
            {
                if (RejectNextLogin) { RejectNextLogin = false; throw new IOException("Synthetic admission failure."); }
                long epoch = accounts.TryGetValue(account, out var before) ? before.Epoch + 1 : 1;
                var next = new LocalAccountSnapshot(SubstitutePreparedAccount ?? account, owner, epoch, LocalEntryPhase.Authenticated, [], null);
                return ValueTask.FromResult<IPreparedLocalEntryWrite>(new MemoryWrite(next, () =>
                {
                    lock (sync) { accounts[account] = next; Commits++; }
                }));
            }
        }
        public override Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
        {
            lock (sync)
            {
                var account = accounts.Values.Single(row => row.OwnerGuid == owner && row.Epoch == epoch);
                return Task.FromResult(SubstituteReadAccount == null ? account : account with { Account = SubstituteReadAccount });
            }
        }
        public override Task ReleaseOwnerAsync(Guid owner, CancellationToken token)
        {
            lock (sync)
            {
                var account = accounts.Values.SingleOrDefault(row => row.OwnerGuid == owner);
                if (account != null) accounts[account.Account] = account with { OwnerGuid = Guid.Empty, Phase = LocalEntryPhase.Exited };
            }
            return Task.CompletedTask;
        }
    }
    private sealed class MemoryWrite(LocalAccountSnapshot proposed, Action commit) : IPreparedLocalEntryWrite
    {
        public LocalAccountSnapshot Proposed => proposed;
        public void Commit() => commit();
        public void Dispose() { }
    }
}
