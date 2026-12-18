using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace HF100.CloudGateway;

internal sealed partial class AccountStore
{
    private const int Iterations = 600000;
    private const string CreateAccountsSql = CloudAccountSchema.CreateSql;

    private readonly string connectionString;
    private readonly string database;
    private readonly Guid serverUuid;
    private readonly Guid? sharedDatabaseId;
    private static readonly byte[] UnknownSalt = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] UnknownHash = RandomNumberGenerator.GetBytes(32);

    internal AccountStore(string connectionString, string? expectedServerUuid = null,Guid? expectedDatabaseId=null)
    {
        if(expectedDatabaseId==Guid.Empty)throw new ArgumentException("An expected game database identity must be nonempty.",nameof(expectedDatabaseId));
        var options = ConnectionOptions(connectionString);
        this.connectionString = options.ConnectionString;
        database = options.Database;
        Guid? expected = ParseExpectedUuid(expectedServerUuid);
        using var connection = new MySqlConnection(this.connectionString);
        connection.Open();
        serverUuid = ValidateServerAsync(connection, database, expected, default).GetAwaiter().GetResult();
        var schema=ValidateSchemaAsync(connection, database, allowEmpty: false, default).GetAwaiter().GetResult();
        sharedDatabaseId=schema.SharedDatabaseId;
        if(expectedDatabaseId is Guid id && sharedDatabaseId!=id)
            throw new InvalidDataException("Gateway and game database identities differ.");
    }

    internal static async Task InitializeDatabaseAsync(string connectionString, CancellationToken token = default,
        string? expectedServerUuid = null)
    {
        var options = ConnectionOptions(connectionString);
        options.Pooling = false;
        Guid? expected = ParseExpectedUuid(expectedServerUuid);
        await using var connection = new MySqlConnection(options.ConnectionString);
        await connection.OpenAsync(token);
        await ValidateServerAsync(connection, options.Database, expected, token);
        string lockName = "s9a1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(options.Database)))[..59];
        using (var ownership = connection.CreateCommand())
        {
            ownership.CommandText = "SELECT GET_LOCK(@name,10)";
            ownership.CommandTimeout = 15;
            ownership.Parameters.AddWithValue("@name", lockName);
            if (Convert.ToInt32(await ownership.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Another process is initializing this MySQL account schema.");
        }
        // This dedicated connection holds the schema lock until disposal. Every
        // existing object is validated before this entry point may execute DDL.
        var schema = await ValidateSchemaAsync(connection, options.Database, allowEmpty: true, token);
        if (!schema.AccountsExist)
        {
            using var create = connection.CreateCommand();
            create.CommandText = CreateAccountsSql;
            await create.ExecuteNonQueryAsync(token);
            await ValidateSchemaAsync(connection, options.Database, allowEmpty: false, token);
        }
    }

    internal static bool TryNormalize(string? input, out string account)
    {
        account = (input ?? "").Trim().ToLowerInvariant();
        return AccountPattern().IsMatch(account);
    }

    internal static bool ValidPassword(string? password) => password is { Length: >= 8 and <= 128 };

    internal async Task<string?> RegisterAsync(string account, string password, CancellationToken token = default)
    {
        account = ValidatedAccount(account, password);
        token.ThrowIfCancellationRequested();
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] hash = Derive(password, salt);
        MySqlConnection? connection = null;
        MySqlTransaction? transaction = null;
        Exception? failure = null;
        bool commitAttempted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            connection = await OpenAsync(token);
            transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await RequireWriteAdmissionAsync(connection,transaction,token);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc)
                VALUES(@account,@salt,@hash,@iterations,@created)
                """;
            command.Parameters.AddWithValue("@account", account);
            command.Parameters.AddWithValue("@salt", salt);
            command.Parameters.AddWithValue("@hash", hash);
            command.Parameters.AddWithValue("@iterations", Iterations);
            command.Parameters.AddWithValue("@created", DateTime.UtcNow);
            await command.ExecuteNonQueryAsync(token);
            uint mid = checked((uint)command.LastInsertedId);
            if (mid == 0)
                throw new InvalidDataException("The account allocator returned an invalid identity.");
            token.ThrowIfCancellationRequested();
            await RequireWriteAdmissionAsync(connection,transaction,token);
            commitAttempted = true;
            await transaction.CommitAsync(CancellationToken.None);
            return mid.ToString(CultureInfo.InvariantCulture);
        }
        catch (MySqlException exception) when (exception.Number == 1062 && !commitAttempted)
        {
            failure = exception;
            return null;
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hash);
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            catch (Exception cleanup) when (failure is not null)
            {
                failure.Data["AccountTransactionCleanup"] = cleanup.GetType().Name;
            }
            finally
            {
                if (connection is not null)
                {
                    try { await connection.DisposeAsync(); }
                    catch (Exception cleanup) when (failure is not null)
                    {
                        failure.Data["AccountConnectionCleanup"] = cleanup.GetType().Name;
                    }
                }
            }
        }
    }

    internal async Task<string?> AuthenticateAsync(string account, string password, CancellationToken token = default)
    {
        account = ValidatedAccount(account, password);
        token.ThrowIfCancellationRequested();
        string? mid = null;
        byte[] salt = UnknownSalt;
        byte[] expected = UnknownHash;
        await using (var connection = await OpenAsync(token))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT account_mid,password_salt,password_hash,iterations FROM accounts WHERE account=@account";
            command.Parameters.AddWithValue("@account", account);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token))
            {
                uint id = reader.GetUInt32(0);
                salt = reader.GetFieldValue<byte[]>(1);
                expected = reader.GetFieldValue<byte[]>(2);
                if (id == 0 || salt.Length != 32 || expected.Length != 32 || reader.GetInt32(3) != Iterations)
                    throw new InvalidDataException("Invalid stored account or password parameters.");
                mid = id.ToString(CultureInfo.InvariantCulture);
            }
        }
        token.ThrowIfCancellationRequested();
        byte[] actual = Derive(password, salt);
        try
        {
            token.ThrowIfCancellationRequested();
            return CryptographicOperations.FixedTimeEquals(expected, actual) ? mid : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken token)
    {
        var connection = new MySqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(token);
            await ValidateServerAsync(connection, database, serverUuid, token);
            if(sharedDatabaseId is Guid id)
            {
                var state=await MySqlSchemaMigrations.ReadStateAsync(connection,null,"",token);
                if(state is not {Phase:MySqlStoragePhase.Active,WriteAdmissionOpened:true} || state.DatabaseId!=id
                    ||!state.Modules.Split(',').Contains(CloudAccountSchema.Module,StringComparer.Ordinal))
                    throw new InvalidOperationException("The shared MySQL game database no longer admits this account service.");
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task RequireWriteAdmissionAsync(MySqlConnection connection,MySqlTransaction transaction,CancellationToken token)
    {
        if(sharedDatabaseId is not Guid id)return;
        try {await MySqlCloudAccountAccess.RequireWriteAsync(connection,transaction,id,token);}
        catch(InvalidOperationException error){throw new AccountStoreUnavailableException(error);}
    }

    private static string ValidatedAccount(string account, string password)
    {
        if (!TryNormalize(account, out string normalized) || !ValidPassword(password))
            throw new ArgumentException("The account or password format is invalid.");
        return normalized;
    }

    private static MySqlConnectionStringBuilder ConnectionOptions(string connectionString)
    {
        MySqlConnectionStringBuilder options;
        try { options = new MySqlConnectionStringBuilder(connectionString); }
        catch (ArgumentException)
        {
            throw new ArgumentException("The MySQL account connection configuration is invalid.");
        }
        if (string.IsNullOrWhiteSpace(options.Server) || string.IsNullOrWhiteSpace(options.UserID) ||
            options.Database.Length is < 1 or > 64 || !options.Database.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') ||
            options.Database.ToLowerInvariant() is "mysql" or "sys" or "information_schema" or "performance_schema" ||
            options.ConnectionProtocol != MySqlConnectionProtocol.Sockets || options.AllowUserVariables || options.NoBackslashEscapes)
            throw new ArgumentException("Select a MySQL database and TCP endpoint.");
        options.PersistSecurityInfo = false;
        options.AutoEnlist = false;
        options.IgnoreCommandTransaction = false;
        options.AllowLoadLocalInfile = false;
        options.ConnectionReset = true;
        options.ConnectionTimeout = 5;
        options.DefaultCommandTimeout = 15;
        options.DateTimeKind = MySqlDateTimeKind.Utc;
        return options;
    }

    private static Guid? ParseExpectedUuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!Guid.TryParse(value, out Guid uuid) || uuid == Guid.Empty)
            throw new ArgumentException("The expected MySQL account server UUID is invalid.");
        return uuid;
    }

    private static async Task<Guid> ValidateServerAsync(MySqlConnection connection, string database,
        Guid? expectedUuid, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT VERSION(),@@version_comment,@@server_uuid,DATABASE()";
        Guid observed;
        await using (var rows = await command.ExecuteReaderAsync(token))
        {
            if (!await rows.ReadAsync(token) ||
                !Version.TryParse(rows.GetString(0).Split('-')[0], out Version? version) || version < new Version(8, 4) ||
                !rows.GetString(1).StartsWith("MySQL ", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(rows.GetString(2), out observed) || observed == Guid.Empty ||
                expectedUuid.HasValue && observed != expectedUuid.Value || rows.IsDBNull(3) || rows.GetString(3) != database)
                throw new InvalidOperationException("The MySQL account server version or configured instance identity differs.");
        }
        command.CommandText = """
            SET SESSION time_zone='+00:00',
                SESSION sql_mode='STRICT_ALL_TABLES,ONLY_FULL_GROUP_BY,NO_ENGINE_SUBSTITUTION',
                SESSION innodb_lock_wait_timeout=5
            """;
        await command.ExecuteNonQueryAsync(token);
        return observed;
    }

    private static async Task<(bool AccountsExist,Guid? SharedDatabaseId)> ValidateSchemaAsync(MySqlConnection connection, string database,
        bool allowEmpty, CancellationToken token)
    {
        var tables=await MySqlSchemaValidator.ReadTablesAsync(connection,token);
        if(tables.ContainsKey(MySqlSchemaMigrations.StateTable.Name))
        {
            // The game's canonical module validator owns the complete shared
            // table set. Credential initialization never adds tables to it.
            var state=await MySqlCloudAccountAccess.ValidateAsync(connection,token);
            return (true,state.DatabaseId);
        }
        if(tables.Count>1 || tables.Count==1 && !tables.ContainsKey(CloudAccountSchema.TableName))
            throw new InvalidDataException("The MySQL account schema contains foreign or unsupported objects.");
        bool exists=tables.ContainsKey(CloudAccountSchema.TableName);
        using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("@database", database);
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=@database)
                +(SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=@database)
                +(SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA=@database)
            """;
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) != 0)
            throw new InvalidDataException("The MySQL account schema contains unsupported executable objects.");
        if (!exists)
        {
            if (!allowEmpty)
                throw new InvalidDataException("Initialize the dedicated MySQL account schema before starting the gateway.");
            return (false,null);
        }
        await MySqlSchemaValidator.ValidateTableAsync(connection,
            new MySqlTableDefinition(CloudAccountSchema.TableName,CloudAccountSchema.CreateSql),token);
        return (true,null);
    }

    private static byte[] Derive(string password, byte[] salt)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Iterations, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    [GeneratedRegex("\\A[a-z0-9_]{3,32}\\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AccountPattern();

}

internal sealed class AccountStoreUnavailableException(Exception inner)
    : InvalidOperationException("The shared game database is not available for account registration.",inner);
