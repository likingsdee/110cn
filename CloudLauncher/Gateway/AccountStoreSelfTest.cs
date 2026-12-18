using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace HF100.CloudGateway;

internal static class AccountStoreSelfTest
{
    internal static async Task RunAsync(string directory)
    {
        string file = Path.Combine(directory, "filesystem-accounts.db");
        await RejectAsync(() => { _ = new AccountStore(file); return Task.CompletedTask; }, "filesystem account storage is rejected");
        Check(!File.Exists(file), "invalid connection configuration never creates a database file");

        await using var database = await GatewayMySqlTestDatabase.CreateAsync();
        await RejectAsync(() => { _ = new AccountStore(database.ConnectionString, database.ExpectedServerUuid); return Task.CompletedTask; },
            "runtime startup rejects a missing accounts table");
        Check((await TableNamesAsync(database.ConnectionString)).Length == 0, "runtime validation performs no DDL");
        await RejectAsync(() => AccountStore.InitializeDatabaseAsync(database.ConnectionString,
            expectedServerUuid: Guid.NewGuid().ToString("D")), "maintenance rejects a different MySQL server UUID");
        Check((await TableNamesAsync(database.ConnectionString)).Length == 0, "rejected instance identity performs no DDL");
        await AccountStore.InitializeDatabaseAsync(database.ConnectionString);
        await AccountStore.InitializeDatabaseAsync(database.ConnectionString);
        Check((await TableNamesAsync(database.ConnectionString)).SequenceEqual(new[] { "accounts" }), "account schema initialization is idempotent");
        await RejectAsync(() => { _ = new AccountStore(database.ConnectionString, Guid.NewGuid().ToString("D")); return Task.CompletedTask; },
            "runtime startup rejects a different MySQL server UUID");

        const string password = "MySqlStoreSelfTest!9872";
        var store = new AccountStore(database.ConnectionString, database.ExpectedServerUuid);
        string? first = await store.RegisterAsync("stored_user", password);
        Check(PositiveMid(first), "MySQL allocates a positive uint MID");
        Check(await store.AuthenticateAsync("stored_user", password) == first, "registered password authenticates its stable MID");
        Check(await store.AuthenticateAsync("stored_user", "WrongPassword!3344") == null, "wrong password is rejected");
        Check(await store.AuthenticateAsync("missing_user", password) == null, "unknown account is rejected");
        var restarted = new AccountStore(database.ConnectionString, database.ExpectedServerUuid);
        Check(await restarted.AuthenticateAsync("stored_user", password) == first, "account and MID persist across store restart");

        string?[] duplicates = await Task.WhenAll(
            Task.Run(() => store.RegisterAsync("duplicate_user", password)),
            Task.Run(() => restarted.RegisterAsync("duplicate_user", password)));
        Check(duplicates.Count(mid => mid != null) == 1, "concurrent duplicate registration creates exactly one account");
        Check(await store.AuthenticateAsync("duplicate_user", password) == duplicates.Single(mid => mid != null),
            "duplicate race preserves the winning account identity");
        string?[] parallel = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(index => Task.Run(() => store.RegisterAsync("parallel_user_" + index.ToString(CultureInfo.InvariantCulture), password))));
        Check(parallel.All(PositiveMid) && parallel.Distinct(StringComparer.Ordinal).Count() == parallel.Length
            && !parallel.Contains(first) && !parallel.Intersect(duplicates.Where(mid => mid != null), StringComparer.Ordinal).Any(),
            "parallel distinct registrations allocate unique stable MIDs");

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try
            {
                await store.RegisterAsync("canceled_user", password, canceled.Token);
                throw new InvalidOperationException("FAIL: a canceled registration completed.");
            }
            catch (OperationCanceledException) { }
        }
        await VerifyStoredCredentialsAsync(database.ConnectionString, password, expectedRows: 10);
        await RejectForeignSchemaAsync();
        await RejectMalformedTableAsync();
        await SharedDatabaseAsync();
        await RejectLegacyGameInitializationAsync();
        await InitializationLockAsync();
        Console.WriteLine("PASS: real MySQL account schema, metadata-only startup, UUID fencing, restart identity, duplicate/parallel registration, cancellation and salted PBKDF2 persistence.");
    }

    private static async Task SharedDatabaseAsync()
    {
        const string password="SharedDatabaseTest!9327";
        await using var database=await GatewayMySqlTestDatabase.CreateAsync();
        Guid id=await database.InitializeSharedAsync(startWriter:false);
        string seeded=await SeedCredentialAsync(database.ConnectionString,"migrated_user",password);
        var accounts=new AccountStore(database.ConnectionString,database.ExpectedServerUuid,id);
        await RejectAsync(()=>accounts.RegisterAsync("hostless_user",password),"shared registration requires the game Host writer");
        await RejectAsync(()=>{_=new AccountStore(database.ConnectionString,database.ExpectedServerUuid,Guid.NewGuid());return Task.CompletedTask;},
            "shared credentials bind to the game DatabaseId");
        await database.StartWriterAsync();
        var game=new MySqlStateStore(database.Writer);
        await game.InitializeAsync(default);
        await game.InitializeLocalEntryAsync(default);
        await game.WriteBatchAsync([new("shared-game-progress","preserved-progress")],default);
        string before=await GameFactsAsync(database.ConnectionString);
        string? registered=await accounts.RegisterAsync("shared_user",password);
        Check(PositiveMid(registered)&&registered!=seeded,"shared credentials allocate a new stable MID");
        Check(await accounts.AuthenticateAsync("migrated_user",password)==seeded,"credential rows present before the first Host writer remain usable");
        Check(await GameFactsAsync(database.ConnectionString)==before
            &&await game.ReadAsync("shared-game-progress",default)=="preserved-progress","credential registration preserves existing game facts");
        await using(var connection=new MySqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await MySqlCloudAccountAccess.ValidateAsync(connection,default);
        }
        await database.StopWriterAsync();
        await AccountStore.InitializeDatabaseAsync(database.ConnectionString);
        Check(await GameFactsAsync(database.ConnectionString)==before,"gateway initialization validates the shared schema without modifying game data");
        await database.StartWriterAsync();
        var restartedGame=new MySqlStateStore(database.Writer);
        await restartedGame.InitializeAsync(default);
        await restartedGame.InitializeLocalEntryAsync(default);
        Check(await restartedGame.ReadAsync("shared-game-progress",default)=="preserved-progress"
            &&await accounts.AuthenticateAsync("shared_user",password)==registered,"Host storage restarts with credentials and game progress in the same database");
        await database.StopWriterAsync();
        await ExecuteAsync(database.ConnectionString,"CREATE TABLE foreign_data(id INT NOT NULL PRIMARY KEY) ENGINE=InnoDB");
        await RejectAsync(()=>{_=new AccountStore(database.ConnectionString,database.ExpectedServerUuid,id);return Task.CompletedTask;},
            "shared schema validation still rejects unknown game objects");
        await ExecuteAsync(database.ConnectionString,"DROP TABLE foreign_data");
        Console.WriteLine("PASS: canonical shared game/auth database, DatabaseId fencing, Host writer admission, preexisting credentials, preserved game facts and Host storage restart.");
    }

    private static async Task RejectLegacyGameInitializationAsync()
    {
        await using var database=await GatewayMySqlTestDatabase.CreateAsync();
        var factory=new MySqlConnectionFactory(database.ConnectionString,database.Schema,Guid.Parse(database.ExpectedServerUuid));
        var state=await MySqlSchemaMigrations.PrepareAsync(factory,["foundation","local-entry"],default,freshCloudOnly:true);
        await MySqlReleaseInitialization.InitializeAsync(factory,state.DatabaseId,default);
        await MySqlStorageActivation.ActivateFreshCloudAsync(factory,state.DatabaseId,default);
        string before=await GameFactsAsync(database.ConnectionString);
        await RejectAsync(()=>AccountStore.InitializeDatabaseAsync(database.ConnectionString),"gateway cannot independently add authentication to an existing game database");
        Check(!(await TableNamesAsync(database.ConnectionString)).Contains("accounts")
            &&await GameFactsAsync(database.ConnectionString)==before,"rejected game initialization leaves its tables and data unchanged");
    }

    private static async Task<string> SeedCredentialAsync(string connectionString,string account,string password)
    {
        byte[] salt=RandomNumberGenerator.GetBytes(32);
        byte[] hash=Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
        try
        {
            await using var connection=new MySqlConnection(connectionString);
            await connection.OpenAsync();
            using var command=connection.CreateCommand();
            command.CommandText="INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc) VALUES(@account,@salt,@hash,600000,@created)";
            command.Parameters.AddWithValue("@account",account);
            command.Parameters.AddWithValue("@salt",salt);
            command.Parameters.AddWithValue("@hash",hash);
            command.Parameters.AddWithValue("@created",DateTime.UtcNow);
            await command.ExecuteNonQueryAsync();
            return checked((uint)command.LastInsertedId).ToString(CultureInfo.InvariantCulture);
        }
        finally{CryptographicOperations.ZeroMemory(hash);}
    }

    private static async Task<string> GameFactsAsync(string connectionString)
    {
        await using var connection=new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var command=connection.CreateCommand();
        command.CommandText="SELECT CAST(JSON_OBJECT('cera',cera,'epoch',epoch,'phase',phase,'revision',asset_revision,'gold',cargo_gold) AS CHAR) FROM local_entry_accounts WHERE account='local'";
        return (string)(await command.ExecuteScalarAsync()??throw new InvalidOperationException("The shared game account is missing."));
    }

    private static async Task InitializationLockAsync()
    {
        await using var database=await GatewayMySqlTestDatabase.CreateAsync();
        await using var owner=new MySqlConnection(database.ConnectionString);
        await owner.OpenAsync();
        string lockName="s9a1:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(database.Schema)))[..59];
        using var command=owner.CreateCommand();
        command.CommandText="SELECT GET_LOCK(@name,0)";
        command.Parameters.AddWithValue("@name",lockName);
        Check(Convert.ToInt32(await command.ExecuteScalarAsync())==1,"game maintenance lock acquired");
        try
        {
            using var cancellation=new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            try
            {
                await AccountStore.InitializeDatabaseAsync(database.ConnectionString,cancellation.Token);
                throw new InvalidOperationException("Account initialization bypassed the game schema maintenance lock.");
            }
            catch(OperationCanceledException) { }
            Check((await TableNamesAsync(database.ConnectionString)).Length==0,"canceled maintenance wait performs no DDL");
        }
        finally
        {
            command.CommandText="SELECT RELEASE_LOCK(@name)";
            await command.ExecuteScalarAsync();
        }
        await AccountStore.InitializeDatabaseAsync(database.ConnectionString);
        Check((await TableNamesAsync(database.ConnectionString)).SequenceEqual(new[]{"accounts"}),"initialization succeeds after maintenance ownership is released");
    }

    private static async Task VerifyStoredCredentialsAsync(string connectionString, string password, int expectedRows)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var columns = connection.CreateCommand();
        columns.CommandText = """
            SELECT COLUMN_NAME FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='accounts' ORDER BY ORDINAL_POSITION
            """;
        var names = new List<string>();
        await using (var reader = await columns.ExecuteReaderAsync())
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        Check(names.SequenceEqual(new[] { "account_mid", "account", "password_salt", "password_hash", "iterations", "created_utc" }),
            "credential table contains only account metadata, salt and password hash");
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT account_mid,account,password_salt,password_hash,iterations,created_utc FROM accounts ORDER BY account_mid";
        var salts = new HashSet<string>(StringComparer.Ordinal);
        var identities = new HashSet<uint>();
        int count = 0;
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            await using var rows = await query.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                count++;
                uint mid = rows.GetUInt32(0);
                string account = Encoding.ASCII.GetString(rows.GetFieldValue<byte[]>(1));
                byte[] salt = rows.GetFieldValue<byte[]>(2);
                byte[] stored = rows.GetFieldValue<byte[]>(3);
                Check(mid > 0 && identities.Add(mid) && account != "canceled_user", "registered rows have unique MIDs and canceled writes are absent");
                Check(salt.Length == 32 && stored.Length == 32 && rows.GetInt32(4) == 600000 && salts.Add(Convert.ToHexString(salt)),
                    "each account has an independent 32-byte salt and PBKDF2-SHA256 hash");
                byte[] derived = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, 600000, HashAlgorithmName.SHA256, 32);
                try { Check(CryptographicOperations.FixedTimeEquals(derived, stored), "stored password hash matches its own salt and iteration count"); }
                finally { CryptographicOperations.ZeroMemory(derived); }
                Check(rows.GetDateTime(5) <= DateTime.UtcNow.AddMinutes(1), "registration timestamp is persisted");
            }
        }
        finally { CryptographicOperations.ZeroMemory(passwordBytes); }
        Check(count == expectedRows, "registration transactions create one complete credential row each");
    }

    private static async Task RejectForeignSchemaAsync()
    {
        await using var database = await GatewayMySqlTestDatabase.CreateAsync();
        await ExecuteAsync(database.ConnectionString, "CREATE TABLE foreign_data(id INT NOT NULL PRIMARY KEY) ENGINE=InnoDB");
        await RejectAsync(() => AccountStore.InitializeDatabaseAsync(database.ConnectionString), "maintenance refuses a foreign populated schema");
        Check((await TableNamesAsync(database.ConnectionString)).SequenceEqual(new[] { "foreign_data" }),
            "rejected foreign schema remains unchanged");
    }

    private static async Task RejectMalformedTableAsync()
    {
        await using var database = await GatewayMySqlTestDatabase.CreateAsync();
        await ExecuteAsync(database.ConnectionString, "CREATE TABLE accounts(account_mid INT NOT NULL PRIMARY KEY) ENGINE=InnoDB COMMENT='s9a1-cloud-auth/v1'");
        string before = await CreateSqlAsync(database.ConnectionString);
        await RejectAsync(() => AccountStore.InitializeDatabaseAsync(database.ConnectionString), "maintenance refuses a malformed existing account table");
        await RejectAsync(() => { _ = new AccountStore(database.ConnectionString, database.ExpectedServerUuid); return Task.CompletedTask; },
            "runtime refuses a malformed account table");
        Check(await CreateSqlAsync(database.ConnectionString) == before, "validation does not rewrite a malformed existing table");
    }

    private static async Task<string[]> TableNamesAsync(string connectionString)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() ORDER BY TABLE_NAME";
        var names = new List<string>();
        await using var rows = await query.ExecuteReaderAsync();
        while (await rows.ReadAsync()) names.Add(rows.GetString(0));
        return names.ToArray();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> CreateSqlAsync(string connectionString)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SHOW CREATE TABLE accounts";
        await using var reader = await command.ExecuteReaderAsync();
        Check(await reader.ReadAsync(), "existing malformed table can be inspected");
        return reader.GetString(1);
    }

    private static async Task RejectAsync(Func<Task> action, string name)
    {
        try { await action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or InvalidDataException or MySqlException) { return; }
        throw new InvalidOperationException("FAIL: " + name);
    }

    private static bool PositiveMid(string? value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint mid) && mid > 0;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
    }
}
