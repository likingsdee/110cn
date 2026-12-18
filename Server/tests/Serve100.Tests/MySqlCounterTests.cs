using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlCounterTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL counter serializes competing opens and fences the replaced owner", ReplacedOwner);
        yield return ("MySQL adjustment rolls back both snapshots when the counter receipt insert fails", SharedRollback);
        yield return ("MySQL counter and adjustment initialization requires the enabled modules", ModuleBoundaries);
    }

    private static async Task ReplacedOwner()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, ["foundation", "counter"], token);
        ICounterStore counter = new MySqlStateStore(lease);
        await counter.InitializeCounterAsync(token);

        const uint id = 42;
        var former = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        using var first = await counter.PrepareOpenAsync(id, former, token);
        Task<IPreparedCounterWrite> waiting = counter.PrepareOpenAsync(id, replacement, token).AsTask();
        Check.True(await counter.ReadCounterAsync(id, token) is null);
        Check.True(!waiting.IsCompleted);
        Check.Equal(1L, first.Proposed.Epoch);
        first.Commit();

        using var second = await waiting;
        Check.Equal(2L, second.Proposed.Epoch);
        Check.Equal(replacement, second.Proposed.Owner);
        Check.Equal(first.Proposed, (await counter.ReadCounterAsync(id, token))!);
        second.Commit();

        var old = first.Proposed;
        await Check.ThrowsAsync<CounterLeaseException>(async () =>
        {
            using var stale = await counter.PrepareAddAsync(old, Add(old, 10, 1), token);
        });
        var next = Add(second.Proposed, 3, 2);
        using (var prepared = await counter.PrepareAddAsync(second.Proposed, next, token))
            prepared.Commit();
        ICounterStore reopened = new MySqlStateStore(lease);
        Check.Equal(next, (await reopened.ReadCounterAsync(id, token))!);
        Check.Equal(1L, await ReceiptCountAsync(fixture.Factory, token));
    }

    private static async Task SharedRollback()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, ["foundation", "counter", "adjustment"], token);
        var store = new MySqlStateStore(lease);
        await store.InitializeCounterAsync(token);
        await store.InitializeAdjustmentAsync(token);
        const uint id = 55;
        CounterSnapshot before;
        using (var open = await store.PrepareOpenAsync(id, Guid.NewGuid(), token))
        {
            before = open.Proposed;
            open.Commit();
        }

        var empty = AdjustmentSnapshot.Empty(id);
        Check.Equal(empty, await store.ReadAdjustmentAsync(id, token));
        var next = Add(before, 5, 1);
        var adjustment = new AdjustmentSnapshot(id, 5, 1, next.Value, next.Revision);
        await ExecuteAsync(fixture.Factory, """
            CREATE TRIGGER abort_counter_receipt BEFORE INSERT ON test_counter_commits
            FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic receipt write failure'
            """, token);
        await Check.ThrowsAsync<CounterPersistenceException>(async () =>
        {
            using var failed = await store.PrepareAdjustmentAsync(before, next, empty, adjustment, token);
        });
        Check.Equal(before, (await store.ReadCounterAsync(id, token))!);
        Check.Equal(empty, await store.ReadAdjustmentAsync(id, token));
        Check.Equal(0L, await ReceiptCountAsync(fixture.Factory, token));
        await ExecuteAsync(fixture.Factory, "DROP TRIGGER abort_counter_receipt", token);

        using (var abandoned = await store.PrepareAdjustmentAsync(before, next, empty, adjustment, token))
        {
            Check.Equal(next, abandoned.ProposedCounter);
            Check.Equal(adjustment, abandoned.ProposedAdjustment);
        }
        Check.Equal(before, (await store.ReadCounterAsync(id, token))!);
        Check.Equal(empty, await store.ReadAdjustmentAsync(id, token));
        using (var prepared = await store.PrepareAdjustmentAsync(before, next, empty, adjustment, token))
            prepared.Commit();

        var reopened = new MySqlStateStore(lease);
        Check.Equal(next, (await reopened.ReadCounterAsync(id, token))!);
        Check.Equal(adjustment, await reopened.ReadAdjustmentAsync(id, token));
        Check.Equal(1L, await ReceiptCountAsync(fixture.Factory, token));

        await Check.ThrowsAsync<CounterLeaseException>(async () =>
        {
            using var stale = await reopened.PrepareAdjustmentAsync(next, Add(next, -1, 2),
                empty, adjustment, token);
        });
        Check.Equal(next, (await reopened.ReadCounterAsync(id, token))!);
        Check.Equal(1L, await ReceiptCountAsync(fixture.Factory, token));
    }

    private static async Task ModuleBoundaries()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, ["foundation"], token);
        var store = new MySqlStateStore(lease);
        await Check.ThrowsAsync<InvalidOperationException>(() => store.InitializeCounterAsync(token));
        await Check.ThrowsAsync<InvalidOperationException>(() => store.InitializeAdjustmentAsync(token));
        await using var db = await fixture.Factory.OpenAsync(token);
        var tables = await MySqlSchemaValidator.ReadTablesAsync(db, token);
        Check.True(!tables.ContainsKey("test_counter_state") && !tables.ContainsKey("test_adjustment_state"));
    }

    private static CounterSnapshot Add(CounterSnapshot before, int delta, long request) => before with
    {
        Value = before.Value + delta,
        Revision = before.Revision + 1,
        LastRequestId = request,
        LastDelta = delta
    };

    internal static async Task ExecuteAsync(MySqlConnectionFactory factory, string sql, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    internal static async Task<long> ReceiptCountAsync(MySqlConnectionFactory factory, CancellationToken token)
    {
        await using var db = await factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM test_counter_commits";
        return Convert.ToInt64(await command.ExecuteScalarAsync(token));
    }

    internal static async Task<MySqlWriteLease> ActivateAsync(
        MySqlConnectionFactory factory, IReadOnlyCollection<string> modules, CancellationToken token)
    {
        var prepared = await MySqlSchemaMigrations.PrepareAsync(factory, modules, token);
        await ExecuteAsync(factory, "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1", token);
        return await MySqlWriteLease.AcquireAsync(factory, prepared.DatabaseId, token);
    }
}
