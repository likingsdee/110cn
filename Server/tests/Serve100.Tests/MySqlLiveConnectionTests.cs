using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLiveConnectionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL verifies the real test instance, rejects a different UUID and redacts authentication failure", OpenVerified);
        yield return ("MySQL connection batches verified bootstrap and resets reused sessions over TLS", BatchedBootstrap);
        yield return ("MySQL integration fixture creates and removes only its generated schema", FixtureIsolation);
        yield return ("MySQL exhausted pool times out cancels and recovers every slot without leaking credentials", PoolRecovery);
        yield return ("MySQL stalled loopback handshake obeys deadline and cancellation and closes its socket", HandshakeRecovery);
    }

    private static async Task PoolRecovery()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var held = new List<MySqlConnection>();
        try
        {
            for (int i = 0; i < 16; i++)
                held.Add(await fixture.Factory.OpenAsync(token));
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(150));
            await Check.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await using var unexpected = await fixture.Factory.OpenAsync(cancellation.Token);
            });
            try
            {
                await using var unexpected = await fixture.Factory.OpenAsync(token);
                throw new Exception("An exhausted 16-slot pool accepted another connection.");
            }
            catch (InvalidOperationException error)
            {
                Check.True(error.Message.StartsWith("MySQL connection or identity check failed (error ", StringComparison.Ordinal));
                Check.True(error.InnerException is null);
                Check.True(!error.ToString().Contains("Password", StringComparison.OrdinalIgnoreCase));
            }
            foreach (var connection in held)
                await connection.DisposeAsync();
            held.Clear();
            // Reacquiring the entire capacity catches a leaked cancellation or
            // timeout slot. Each connection still verifies the actual endpoint.
            for (int i = 0; i < 16; i++)
                held.Add(await fixture.Factory.OpenAsync(token));
            Check.Equal(16, held.Select(connection => connection.ServerThread).Distinct().Count());
            await using var dedicated = await fixture.Factory.OpenAsync(token, dedicated: true);
            Check.True(!held.Any(connection => connection.ServerThread == dedicated.ServerThread));
        }
        finally
        {
            foreach (var connection in held)
                await connection.DisposeAsync();
        }
    }

    private static async Task HandshakeRecovery()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            const string secret = "never-published-handshake-secret";
            var options = new MySqlConnectionStringBuilder
            {
                Server = "127.0.0.1", Port = (uint)port, Database = "s9a1_test_handshake",
                UserID = "synthetic", Password = secret, SslMode = MySqlSslMode.Required
            };
            var factory = new MySqlConnectionFactory(options.ConnectionString, options.Database, Guid.NewGuid());
            foreach (bool cancel in new[] { false, true })
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task<MySqlConnection> opening = factory.OpenAsync(cancellation.Token);
                using var accepted = await listener.AcceptTcpClientAsync(token);
                if (cancel)
                    cancellation.Cancel();
                var watch = Stopwatch.StartNew();
                try
                {
                    await using var unexpected = await opening;
                    throw new Exception("A server which never sent a handshake accepted a MySQL connection.");
                }
                catch (OperationCanceledException) when (cancel)
                {
                    Check.True(cancellation.IsCancellationRequested);
                }
                catch (InvalidOperationException error) when (!cancel)
                {
                    Check.True(error.InnerException is null);
                    Check.True(!error.ToString().Contains(secret, StringComparison.Ordinal));
                }
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(12));
                using var closed = CancellationTokenSource.CreateLinkedTokenSource(token);
                closed.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    Check.Equal(0, await accepted.GetStream().ReadAsync(new byte[1], closed.Token));
                }
                catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
                {
                    Check.True(true);
                }
            }
            await factory.ClearPoolAsync();
        }
        finally { listener.Stop(); }
    }

    private static async Task OpenVerified()
    {
        var (configuration, schema, instance) = await MySqlTestDatabase.LoadProfileAsync();

        var factory = new MySqlConnectionFactory(configuration, schema, instance);
        await using var db = await factory.OpenAsync(default);
        using var identity = db.CreateCommand();
        identity.CommandText = "SELECT DATABASE()";
        Check.Equal(schema, (string?)await identity.ExecuteScalarAsync());
        identity.CommandText = "SELECT @@SESSION.time_zone";
        Check.Equal("+00:00", (string?)await identity.ExecuteScalarAsync());
        identity.CommandText = "SELECT @@SESSION.sql_mode";
        Check.True(((string?)await identity.ExecuteScalarAsync())!.Split(',').Contains("STRICT_ALL_TABLES"));
        await using var dedicated = await factory.OpenAsync(default, dedicated: true);
        Check.True(db.ServerThread != dedicated.ServerThread);

        var wrong = new MySqlConnectionFactory(configuration, schema, Guid.NewGuid());
        try
        {
            await using var unexpected = await wrong.OpenAsync(default);
            throw new Exception("A mismatched server UUID was accepted.");
        }
        catch (InvalidOperationException error)
        {
            Check.True(error.Message.Contains("differs", StringComparison.Ordinal));
        }

        const string badPassword = "S9A1-invalid-integration-secret";
        var credentials = new MySqlConnector.MySqlConnectionStringBuilder(configuration) { Password = badPassword };
        var invalid = new MySqlConnectionFactory(credentials.ConnectionString, schema, instance);
        try
        {
            await using var unexpected = await invalid.OpenAsync(default);
            throw new Exception("Invalid authentication was accepted.");
        }
        catch (InvalidOperationException error)
        {
            Check.True(error.Message.Contains("1045", StringComparison.Ordinal));
            Check.True(!error.ToString().Contains(badPassword, StringComparison.Ordinal));
            Check.True(error.InnerException is null);
        }
    }

    private static async Task FixtureIsolation()
    {
        string schema;
        await using (var fixture = await MySqlTestDatabase.CreateAsync())
        {
            schema = fixture.Schema;
            await using var connection = await fixture.Factory.OpenAsync(default);
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE test_marker (id INT PRIMARY KEY) ENGINE=InnoDB";
            await command.ExecuteNonQueryAsync();
        }
        var (configuration, control, instance) = await MySqlTestDatabase.LoadProfileAsync();
        var factory = new MySqlConnectionFactory(configuration, control, instance);
        await using var controlConnection = await factory.OpenAsync(default);
        using var read = controlConnection.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME=@schema";
        read.Parameters.AddWithValue("@schema", schema);
        Check.Equal(0L, Convert.ToInt64(await read.ExecuteScalarAsync()));
    }
}
