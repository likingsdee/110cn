using System.Text;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ICounterStore, IAdjustmentStore
{
    public Task InitializeCounterAsync(CancellationToken token) => InitializeTestModuleAsync("counter", token);

    public Task InitializeAdjustmentAsync(CancellationToken token) => InitializeTestModuleAsync("adjustment", token);

    private async Task InitializeTestModuleAsync(string module, CancellationToken token)
    {
        using var write = await _lease.BeginWriteAsync(token);
        var state = await MySqlSchemaMigrations.ReadStateAsync(write.Connection, write.Transaction, "", token);
        if (state is null || !state.Modules.Split(',').Contains(module, StringComparer.Ordinal))
            throw new InvalidOperationException($"The MySQL schema has not enabled the {module} test module.");
    }

    public async Task<CounterSnapshot?> ReadCounterAsync(uint id, CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadCounterAsync(db, null, id, token);
    }

    private static async Task<CounterSnapshot?> ReadCounterAsync(
        MySqlConnection db, MySqlTransaction? transaction, uint id, CancellationToken token)
    {
        using var command = TestModuleCommand(db, transaction, id, """
            SELECT value,revision,last_request,last_delta,epoch,owner FROM test_counter_state WHERE id=@id
            """);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        return new(id, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3),
            reader.GetInt64(4), Guid.ParseExact(StrictUtf8.GetString(reader.GetFieldValue<byte[]>(5)), "N"));
    }

    public async Task<AdjustmentSnapshot> ReadAdjustmentAsync(uint id, CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadAdjustmentAsync(db, null, id, token) ?? AdjustmentSnapshot.Empty(id);
    }

    private static async Task<AdjustmentSnapshot?> ReadAdjustmentAsync(
        MySqlConnection db, MySqlTransaction? transaction, uint id, CancellationToken token)
    {
        using var command = TestModuleCommand(db, transaction, id, """
            SELECT total_applied,operations,`last_value`,last_revision FROM test_adjustment_state WHERE counter_id=@id
            """);
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token)
            ? new(id, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3))
            : null;
    }

    public ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id, Guid owner, CancellationToken token) =>
        PrepareTestWriteAsync<IPreparedCounterWrite>("Counter open transaction failed", token, async write =>
        {
            // The primary-key insert or duplicate update takes the same row lock on
            // both first open and replacement. Read the epoch only after taking it.
            using var command = TestModuleCommand(write.Connection, write.Transaction, id, """
                INSERT INTO test_counter_state(id,value,revision,last_request,last_delta,epoch,owner)
                VALUES(@id,0,0,0,0,0,@owner)
                ON DUPLICATE KEY UPDATE id=id
                """);
            command.Parameters.Add("@owner", MySqlDbType.VarBinary).Value = OwnerBytes(owner);
            await command.ExecuteNonQueryAsync(token);
            var previous = await ReadCounterAsync(write.Connection, write.Transaction, id, token)
                ?? throw new InvalidDataException("The locked counter row is missing.");
            var next = previous with { Epoch = checked(previous.Epoch + 1), Owner = owner };

            command.CommandText = """
                UPDATE test_counter_state SET epoch=@epoch,owner=@owner WHERE id=@id AND epoch=@previous
                """;
            command.Parameters.AddWithValue("@epoch", next.Epoch);
            command.Parameters.AddWithValue("@previous", previous.Epoch);
            if (await command.ExecuteNonQueryAsync(token) != 1)
                throw new CounterLeaseException();
            return new MySqlCounterWrite(write, next);
        });

    public ValueTask<IPreparedCounterWrite> PrepareAddAsync(
        CounterSnapshot expected, CounterSnapshot next, CancellationToken token) =>
        PrepareTestWriteAsync<IPreparedCounterWrite>("Counter state and receipt transaction failed", token, async write =>
        {
            await UpdateCounterAsync(write, expected, next, token);
            await InsertCounterReceiptAsync(write, next, token);
            return new MySqlCounterWrite(write, next);
        });

    public ValueTask<IPreparedAdjustmentWrite> PrepareAdjustmentAsync(
        CounterSnapshot expectedCounter, CounterSnapshot nextCounter, AdjustmentSnapshot expectedAdjustment,
        AdjustmentSnapshot nextAdjustment, CancellationToken token) =>
        PrepareTestWriteAsync<IPreparedAdjustmentWrite>("Shared counter/adjustment transaction failed", token, async write =>
        {
            uint id = expectedCounter.CounterId;
            if (expectedAdjustment.CounterId != id || nextAdjustment.CounterId != id)
                throw new CounterLeaseException();

            // Lock the counter row before touching the adjustment row. Both modules
            // use that counter fence, including when adjustment has no row yet.
            await UpdateCounterAsync(write, expectedCounter, nextCounter, token);
            var actual = await ReadAdjustmentAsync(write.Connection, write.Transaction, id, token);
            if ((actual ?? AdjustmentSnapshot.Empty(id)) != expectedAdjustment)
                throw new CounterLeaseException();

            using var command = TestModuleCommand(write.Connection, write.Transaction, id, actual is null ? """
                INSERT INTO test_adjustment_state(counter_id,total_applied,operations,`last_value`,last_revision)
                VALUES(@id,@total,@operations,@value,@revision)
                """ : """
                UPDATE test_adjustment_state SET total_applied=@total,operations=@operations,`last_value`=@value,last_revision=@revision
                WHERE counter_id=@id
                """);
            command.Parameters.AddWithValue("@total", nextAdjustment.TotalApplied);
            command.Parameters.AddWithValue("@operations", nextAdjustment.Operations);
            command.Parameters.AddWithValue("@value", nextAdjustment.LastCounterValue);
            command.Parameters.AddWithValue("@revision", nextAdjustment.LastCounterRevision);
            if (await command.ExecuteNonQueryAsync(token) != 1)
                throw new CounterLeaseException();
            await InsertCounterReceiptAsync(write, nextCounter, token);
            return new MySqlAdjustmentWrite(write, nextCounter, nextAdjustment);
        });

    private async ValueTask<T> PrepareTestWriteAsync<T>(
        string failureMessage, CancellationToken token, Func<MySqlWriteTransaction, Task<T>> prepare)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token);
            var prepared = await prepare(write);
            token.ThrowIfCancellationRequested();
            return prepared;
        }
        catch (Exception error)
        {
            try { write?.Dispose(); }
            catch (Exception cleanup) { error.Data["MySqlTestWriteCleanup"] = cleanup.GetType().FullName; }
            token.ThrowIfCancellationRequested();
            if (error is MySqlException)
                throw new CounterPersistenceException(failureMessage, error);
            throw;
        }
    }

    private static async Task UpdateCounterAsync(
        MySqlWriteTransaction write, CounterSnapshot expected, CounterSnapshot next, CancellationToken token)
    {
        if (next.CounterId != expected.CounterId || next.Epoch != expected.Epoch || next.Owner != expected.Owner)
            throw new CounterLeaseException();
        using var command = TestModuleCommand(write.Connection, write.Transaction, expected.CounterId, """
            UPDATE test_counter_state SET value=@value,revision=@revision,last_request=@request,last_delta=@delta
            WHERE id=@id AND epoch=@epoch AND owner=@owner AND revision=@beforeRevision AND last_request=@beforeRequest
            """);
        AddMutationParameters(command, next);
        command.Parameters.AddWithValue("@epoch", expected.Epoch);
        command.Parameters.Add("@owner", MySqlDbType.VarBinary).Value = OwnerBytes(expected.Owner);
        command.Parameters.AddWithValue("@beforeRevision", expected.Revision);
        command.Parameters.AddWithValue("@beforeRequest", expected.LastRequestId);
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new CounterLeaseException();
    }

    private static async Task InsertCounterReceiptAsync(
        MySqlWriteTransaction write, CounterSnapshot next, CancellationToken token)
    {
        using var command = TestModuleCommand(write.Connection, write.Transaction, next.CounterId, """
            INSERT INTO test_counter_commits(counter_id,revision,request_id,delta,value)
            VALUES(@id,@revision,@request,@delta,@value)
            """);
        AddMutationParameters(command, next);
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The counter mutation receipt was not saved.");
    }

    private static void AddMutationParameters(MySqlCommand command, CounterSnapshot next)
    {
        command.Parameters.AddWithValue("@value", next.Value);
        command.Parameters.AddWithValue("@revision", next.Revision);
        command.Parameters.AddWithValue("@request", next.LastRequestId);
        command.Parameters.AddWithValue("@delta", next.LastDelta);
    }

    private static MySqlCommand TestModuleCommand(MySqlConnection db, MySqlTransaction? transaction, uint id, string sql)
    {
        var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("@id", (long)id);
        return command;
    }

    private static byte[] OwnerBytes(Guid owner) => Encoding.ASCII.GetBytes(owner.ToString("N"));

    // Commit failures flow to the session unchanged. A lost COMMIT result must
    // retire the owner instead of being presented as a known prepare rollback.
    private sealed class MySqlCounterWrite(MySqlWriteTransaction write, CounterSnapshot proposed) : IPreparedCounterWrite
    {
        public CounterSnapshot Proposed => proposed;
        public void Commit() => write.Commit();
        public void Dispose() => write.Dispose();
    }

    private sealed class MySqlAdjustmentWrite(
        MySqlWriteTransaction write, CounterSnapshot counter, AdjustmentSnapshot adjustment) : IPreparedAdjustmentWrite
    {
        public CounterSnapshot ProposedCounter => counter;
        public AdjustmentSnapshot ProposedAdjustment => adjustment;
        public void Commit() => write.Commit();
        public void Dispose() => write.Dispose();
    }
}
