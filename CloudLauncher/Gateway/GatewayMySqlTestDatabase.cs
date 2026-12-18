using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace HF100.CloudGateway;

internal sealed class GatewayMySqlTestDatabase : IAsyncDisposable
{
    private const string TestGrantScope = " ON `s9a1\\_test\\_%`.*";
    private readonly MySqlConnection control;
    private bool disposed;
    private MySqlWriteLease? writer;

    private GatewayMySqlTestDatabase(MySqlConnection control, string schema, string connectionString, string expectedServerUuid)
    {
        this.control = control;
        Schema = schema;
        ConnectionString = connectionString;
        ExpectedServerUuid = expectedServerUuid;
    }

    internal string Schema { get; }
    internal string ConnectionString { get; }
    internal string ExpectedServerUuid { get; }
    internal Guid? DatabaseId { get; private set; }
    internal MySqlWriteLease Writer=>writer??throw new InvalidOperationException("The shared test game Host is stopped.");

    internal async Task<Guid> InitializeSharedAsync(CancellationToken token=default,bool startWriter=true)
    {
        var factory=Factory();
        var state=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),token,freshCloudOnly:true);
        await MySqlReleaseInitialization.InitializeAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
        await MySqlStorageActivation.ActivateFreshCloudAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
        DatabaseId=state.DatabaseId;
        if(startWriter)await StartWriterAsync(token);
        return state.DatabaseId;
    }

    internal async Task StartWriterAsync(CancellationToken token=default)
    {
        if(writer is not null)throw new InvalidOperationException("The shared test game Host is already running.");
        if(DatabaseId is not Guid id)throw new InvalidOperationException("Initialize the shared test database first.");
        writer=await MySqlWriteLease.AcquireAsync(Factory(),id,token,expectedModules:CloudAccountSchema.Manifest);
    }

    internal async Task StopWriterAsync()
    {
        var current=writer;
        writer=null;
        if(current is not null)await current.DisposeAsync();
    }

    private MySqlConnectionFactory Factory()=>new(ConnectionString,Schema,Guid.Parse(ExpectedServerUuid));

    internal static async Task<GatewayMySqlTestDatabase> CreateAsync(CancellationToken token = default)
    {
        string? path = Environment.GetEnvironmentVariable("S9A1_MYSQL_TEST_CONFIG");
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Set S9A1_MYSQL_TEST_CONFIG to the isolated MySQL test profile.");
        MySqlConnectionStringBuilder options;
        Guid expected;
        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, token));
            var profile = document.RootElement;
            string database = profile.GetProperty("database").GetString() ?? "";
            expected = profile.GetProperty("serverUuid").GetGuid();
            string connectionString=profile.GetProperty("connectionString").GetString()
                ??throw new InvalidOperationException("The test connection is missing.");
            options = new MySqlConnectionStringBuilder(connectionString);
            if (database.Length is < 11 or > 64 || !database.StartsWith("s9a1_test_", StringComparison.Ordinal) ||
                !database.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') ||
                options.Database != database || expected == Guid.Empty || options.Port is < 1 or > 65535 ||
                options.ConnectionProtocol != MySqlConnectionProtocol.Sockets ||
                !(options.Server.Equals("localhost", StringComparison.OrdinalIgnoreCase) || options.Server is "127.0.0.1" or "::1"))
                throw new InvalidOperationException();
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new InvalidOperationException("The isolated MySQL account test profile is invalid.");
        }
        options.Pooling = false;
        options.PersistSecurityInfo = false;
        options.ConnectionTimeout = 5;
        options.DefaultCommandTimeout = 15;
        var connection = new MySqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(token);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT VERSION(),@@version_comment,@@server_uuid,DATABASE(),@@port";
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                if (!await rows.ReadAsync(token) || !Version.TryParse(rows.GetString(0).Split('-')[0], out Version? version) ||
                    version < new Version(8, 4) || !rows.GetString(1).StartsWith("MySQL ", StringComparison.OrdinalIgnoreCase) ||
                    !Guid.TryParse(rows.GetString(2), out Guid observed) || observed != expected ||
                    rows.IsDBNull(3) || rows.GetString(3) != options.Database || rows.GetUInt32(4) != options.Port)
                    throw new InvalidOperationException("The isolated MySQL account test instance identity differs.");
            }
            command.CommandText = "SELECT CURRENT_ROLE()";
            if (await command.ExecuteScalarAsync(token) is not string role || role != "NONE")
                throw new InvalidOperationException("The MySQL account test user must have no active roles.");
            command.CommandText = "SHOW GRANTS";
            bool granted = false;
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                while (await rows.ReadAsync(token))
                {
                    string grant = rows.GetString(0);
                    int recipient = grant.IndexOf(" TO ", StringComparison.Ordinal);
                    if (recipient < 0 || grant.Contains("WITH GRANT OPTION", StringComparison.Ordinal))
                        throw new InvalidOperationException("The MySQL account test user has an unexpected grant.");
                    string permission = grant[..recipient];
                    if (permission == "GRANT USAGE ON *.*")
                        continue;
                    if (!permission.StartsWith("GRANT ", StringComparison.Ordinal) || !permission.EndsWith(TestGrantScope, StringComparison.Ordinal))
                        throw new InvalidOperationException("The MySQL account test user must be restricted to s9a1_test_ schemas.");
                    granted = true;
                }
            }
            if (!granted)
                throw new InvalidOperationException("The MySQL account test user lacks its dedicated schema grant.");
            string schema = "s9a1_test_gateway_" + Guid.NewGuid().ToString("N");
            command.CommandText = $"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin";
            await command.ExecuteNonQueryAsync(token);
            options.Database = schema;
            return new GatewayMySqlTestDatabase(connection, schema, options.ConnectionString, expected.ToString("D"));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        await StopWriterAsync();
        await using var connection = control;
        // The same validated control connection created this unique schema. A failed
        // or ambiguous CREATE never constructs a disposable fixture.
        await using var pooled = new MySqlConnection(new MySqlConnectionStringBuilder(ConnectionString)
        {
            Pooling = true,
            DateTimeKind = MySqlDateTimeKind.Utc
        }.ConnectionString);
        await MySqlConnection.ClearPoolAsync(pooled);
        using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE `{Schema}`";
        await command.ExecuteNonQueryAsync();
    }
}
