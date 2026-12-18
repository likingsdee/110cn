using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal sealed class MySqlTestDatabase : IAsyncDisposable
{
    private const string Scope = " ON `s9a1\\_test\\_%`.*";
    private readonly MySqlConnection _control;

    private MySqlTestDatabase(MySqlConnection control, MySqlConnectionFactory factory)
    {
        _control = control;
        Factory = factory;
    }

    public MySqlConnectionFactory Factory { get; }
    public string Schema => Factory.Database;

    public static async Task<MySqlTestDatabase> CreateAsync(CancellationToken token = default)
    {
        var (configuration, controlSchema, instance) = await LoadProfileAsync(token);
        var control = new MySqlConnectionFactory(configuration, controlSchema, instance);
        var connection = await control.OpenAsync(token, dedicated: true);
        try
        {
            await AssertRestrictedTestUser(connection, token);
            string schema = "s9a1_test_" + Guid.NewGuid().ToString("N");
            var options = new MySqlConnectionStringBuilder(configuration) { Database = schema };
            var factory = new MySqlConnectionFactory(options.ConnectionString, schema, instance);
            using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin";
            // A failed or ambiguous CREATE never authorizes deletion. Its random name
            // is left for inspection, and a new invocation generates a different name.
            await command.ExecuteNonQueryAsync(token);
            return new MySqlTestDatabase(connection, factory);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    internal static async Task<(string Configuration, string Schema, Guid Instance)> LoadProfileAsync(
        CancellationToken token = default)
    {
        string? path = Environment.GetEnvironmentVariable("S9A1_MYSQL_TEST_CONFIG");
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Set S9A1_MYSQL_TEST_CONFIG to the isolated MySQL test profile.");
        return await ReadProfileAsync(path, token);
    }

    internal static async Task<(string Configuration, string Schema, Guid Instance)> ReadProfileAsync(
        string path, CancellationToken token = default)
    {
        try
        {
            using var profile = JsonDocument.Parse(await File.ReadAllTextAsync(path, token));
            var root = profile.RootElement;
            var schema = root.GetProperty("database").GetString();
            if (schema is null || schema.Length is < 11 or > 64 ||
                !schema.StartsWith("s9a1_test_", StringComparison.Ordinal) ||
                !schema.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new InvalidOperationException();
            Guid instance = root.GetProperty("serverUuid").GetGuid();
            string configuration = root.GetProperty("connectionString").GetString()
                ?? throw new InvalidOperationException();
            // Validate the exact loopback endpoint and schema before any caller
            // opens a connection. Restricted grants are still checked at CREATE.
            _ = new MySqlConnectionFactory(configuration, schema, instance);
            return (configuration, schema, instance);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or
            InvalidOperationException or FormatException or ArgumentException)
        {
            // JSON paths and connector parsing can contain supplied secrets.
            throw new InvalidOperationException("The isolated MySQL test profile is invalid.");
        }
    }

    private static async Task AssertRestrictedTestUser(MySqlConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CURRENT_ROLE()";
        if (await command.ExecuteScalarAsync(token) is not string role || role != "NONE")
            throw new InvalidOperationException("MySQL test credentials must have no active roles.");
        // The FOR CURRENT_USER form omits server-wide mandatory role grants.
        command.CommandText = "SHOW GRANTS";
        await using var reader = await command.ExecuteReaderAsync(token);
        bool prefixGranted = false;
        while (await reader.ReadAsync(token))
        {
            string grant = reader.GetString(0);
            int recipient = grant.IndexOf(" TO ", StringComparison.Ordinal);
            if (recipient < 0 || grant.Contains("WITH GRANT OPTION", StringComparison.Ordinal))
                throw new InvalidOperationException("MySQL test credentials have an unexpected grant.");
            string permission = grant[..recipient];
            if (permission == "GRANT USAGE ON *.*")
                continue;
            if (!permission.StartsWith("GRANT ", StringComparison.Ordinal) ||
                !permission.EndsWith(Scope, StringComparison.Ordinal))
                throw new InvalidOperationException("MySQL test credentials must be restricted to the s9a1_test_ prefix.");
            prefixGranted = true;
        }
        if (!prefixGranted)
            throw new InvalidOperationException("MySQL test credentials lack the dedicated schema grant.");
    }

    public async ValueTask DisposeAsync()
    {
        // The same validated session that created this random schema also drops it.
        await using var connection = _control;
        await Factory.ClearPoolAsync();
        using var command = connection.CreateCommand();
        // Dropping every table and trigger in the disposable schema can outlast
        // a gameplay query, especially with several integration suites running.
        command.CommandTimeout = 120;
        command.CommandText = $"DROP DATABASE `{Schema}`";
        await command.ExecuteNonQueryAsync();
    }
}
