using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlFoundationTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL foundation preserves exact long keys and overwrites only the matching collision entry", ExactKeys);
        yield return ("MySQL foundation rolls back a partially applied batch on a database write failure", AtomicBatch);
    }

    private static async Task ExactKeys()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        IStateStore store = new MySqlStateStore(lease);
        await store.InitializeAsync(token);

        string longKey = string.Concat(Enumerable.Repeat("雪🚀", 1024));
        const string target = "collision target";
        const string other = "unrelated key";
        byte[] hash = Hash(target);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var seed = db.CreateCommand();
            seed.CommandText = """
                INSERT INTO foundation_key_buckets(key_hash) VALUES (@hash);
                INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES (@hash,11,@key,@value)
                """;
            seed.Parameters.Add("@hash", MySqlDbType.Binary).Value = hash;
            seed.Parameters.Add("@key", MySqlDbType.LongBlob).Value = Encoding.UTF8.GetBytes(other);
            seed.Parameters.Add("@value", MySqlDbType.LongBlob).Value = Encoding.UTF8.GetBytes("seed");
            await seed.ExecuteNonQueryAsync(token);
        }
        Check.True(await store.ReadAsync(target, token) is null);
        await store.WriteBatchAsync(
            [new(longKey,"雪\u0000á "), new(target,"first"), new("tail","one"), new("tail ","two"), new(target,"last")], token);

        IStateStore reopened = new MySqlStateStore(lease);
        Check.Equal("雪\u0000á ", (await reopened.ReadAsync(longKey, token))!);
        Check.Equal("last", (await reopened.ReadAsync(target, token))!);
        Check.Equal("one", (await reopened.ReadAsync("tail", token))!);
        Check.Equal("two", (await reopened.ReadAsync("tail ", token))!);
        await reopened.WriteBatchAsync([new(target,"updated")], token);
        Check.Equal("updated", (await store.ReadAsync(target, token))!);

        await using var verify = await fixture.Factory.OpenAsync(token);
        using var row = verify.CreateCommand();
        row.CommandText = "SELECT ordinal,`key`,`value` FROM foundation_state WHERE key_hash=@hash ORDER BY ordinal";
        row.Parameters.Add("@hash", MySqlDbType.Binary).Value = hash;
        await using var data = await row.ExecuteReaderAsync(token);
        Check.True(await data.ReadAsync(token));
        Check.Equal(11L, data.GetInt64(0));
        Check.Equal(other, Encoding.UTF8.GetString(data.GetFieldValue<byte[]>(1)));
        Check.Equal("seed", Encoding.UTF8.GetString(data.GetFieldValue<byte[]>(2)));
        Check.True(await data.ReadAsync(token));
        Check.Equal(12L, data.GetInt64(0));
        Check.Equal(target, Encoding.UTF8.GetString(data.GetFieldValue<byte[]>(1)));
        Check.True(!await data.ReadAsync(token));
    }

    private static async Task AtomicBatch()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        var keys = new[] { "early", "late" }.OrderBy(key => Convert.ToHexString(Hash(key)), StringComparer.Ordinal).ToArray();
        await store.WriteBatchAsync([new(keys[0],"before")], token);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var trigger = db.CreateCommand();
            trigger.CommandText = $$"""
                CREATE TRIGGER abort_foundation_write BEFORE INSERT ON foundation_state FOR EACH ROW
                BEGIN
                    IF HEX(NEW.`key`)='{{Convert.ToHexString(Encoding.UTF8.GetBytes(keys[1]))}}' THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic foundation write failure';
                    END IF;
                END
                """;
            await trigger.ExecuteNonQueryAsync(token);
        }

        await Check.ThrowsAsync<MySqlException>(() => store.WriteBatchAsync(
            [new(keys[1],"unwritten"), new(keys[0],"must roll back")], token));
        Check.Equal("before", (await store.ReadAsync(keys[0], token))!);
        Check.True(await store.ReadAsync(keys[1], token) is null);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM foundation_key_buckets";
            Check.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
        }

        await Check.ThrowsAsync<ArgumentException>(() => store.WriteBatchAsync([new(keys[0],"changed"), new("","invalid")], token));
        Check.Equal("before", (await store.ReadAsync(keys[0], token))!);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => store.WriteBatchAsync([new(keys[0],"canceled")], canceled.Token));
        Check.Equal("before", (await store.ReadAsync(keys[0], token))!);

        // A separate physical connection can lock and read the durable row
        // immediately after both the failed and canceled batch paths.
        await using var observer = await fixture.Factory.OpenAsync(token, dedicated: true);
        await using var transaction = await observer.BeginTransactionAsync(token);
        using var row = new MySqlCommand("""
            SELECT `value` FROM foundation_state WHERE key_hash=@hash AND ordinal=1 FOR UPDATE NOWAIT
            """, observer, transaction);
        row.Parameters.Add("@hash", MySqlDbType.Binary).Value = Hash(keys[0]);
        Check.Bytes("before"u8.ToArray(), (byte[])(await row.ExecuteScalarAsync(token))!);
        await transaction.RollbackAsync(token);
    }

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));

    private static async Task<MySqlWriteLease> ActivateAsync(MySqlConnectionFactory factory, CancellationToken token)
    {
        var prepared = await MySqlSchemaMigrations.PrepareAsync(factory, ["foundation"], token);
        await using (var db = await factory.OpenAsync(token))
        {
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";
            Check.Equal(1, await command.ExecuteNonQueryAsync(token));
        }
        return await MySqlWriteLease.AcquireAsync(factory, prepared.DatabaseId, token);
    }
}
