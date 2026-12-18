using System.Collections.Concurrent;
using System.Diagnostics;
using MySqlConnector;

namespace Serve100.Tests;

internal static partial class MySqlLiveConnectionTests
{
    private static async Task BatchedBootstrap()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        int originalThread;
        await using (var first = await OpenTraced(dedicated: false))
        {
            originalThread = first.ServerThread;
            await RequireBootstrapSession(first, token);
            using var poison = first.CreateCommand();
            poison.CommandText = """
                PREPARE bootstrap_reset_probe FROM 'SELECT 731';
                SET SESSION time_zone='-08:00', SESSION sql_mode='', SESSION innodb_lock_wait_timeout=1;
                SELECT LAST_INSERT_ID(731)
                """;
            await poison.ExecuteNonQueryAsync(token);
        }

        await using (var reused = await OpenTraced(dedicated: false))
        {
            // Ensure the test exercised the same pooled physical connection.
            Check.Equal(originalThread, reused.ServerThread);
            await RequireBootstrapSession(reused, token);
            using var reset = reused.CreateCommand();
            reset.CommandText = "SELECT LAST_INSERT_ID()";
            Check.Equal(0L, Convert.ToInt64(await reset.ExecuteScalarAsync(token)));
            reset.CommandText = "EXECUTE bootstrap_reset_probe";
            try
            {
                await reset.ExecuteScalarAsync(token);
                throw new Exception("A pooled bootstrap retained its previous session's prepared statement.");
            }
            catch (MySqlException error) when (error.Number == 1243) { }

            await using var dedicated = await OpenTraced(dedicated: true);
            Check.True(reused.ServerThread != dedicated.ServerThread);
            await RequireBootstrapSession(dedicated, token);
        }

        async Task<MySqlConnection> OpenTraced(bool dedicated)
        {
            using var scope = new Activity("ConnectionBootstrapProbe").SetIdFormat(ActivityIdFormat.W3C).Start();
            var trace = scope.TraceId;
            var commands = new ConcurrentQueue<string>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "MySqlConnector",
                Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                    options.TraceId == trace ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
                ActivityStopped = activity =>
                {
                    if (activity.TraceId == trace && activity.OperationName == "Execute" &&
                        (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) is string sql)
                        commands.Enqueue(sql);
                }
            };
            ActivitySource.AddActivityListener(listener);
            var connection = await fixture.Factory.OpenAsync(token, dedicated);
            try
            {
                Console.WriteLine($"MySQL bootstrap dedicated={dedicated}: {commands.Count} application commands");
                Check.Equal(1, commands.Count);
                string command = commands.Single();
                Check.True(command.Contains("@@server_uuid", StringComparison.Ordinal));
                Check.True(command.Contains("SET SESSION time_zone", StringComparison.Ordinal));
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }
    }

    private static async Task RequireBootstrapSession(MySqlConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT @@SESSION.time_zone, @@SESSION.sql_mode, @@SESSION.innodb_lock_wait_timeout";
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            Check.True(await reader.ReadAsync(token));
            Check.Equal("+00:00", reader.GetString(0));
            Check.True(reader.GetString(1).Split(',').Order(StringComparer.Ordinal).SequenceEqual(
                new[] { "NO_ENGINE_SUBSTITUTION", "ONLY_FULL_GROUP_BY", "STRICT_ALL_TABLES" }));
            Check.Equal(4, reader.GetInt32(2));
        }
        command.CommandText = "SHOW SESSION STATUS LIKE 'Ssl_cipher'";
        await using var tls = await command.ExecuteReaderAsync(token);
        Check.True(await tls.ReadAsync(token));
        Check.True(!string.IsNullOrWhiteSpace(tls.GetString(1)));
    }
}
