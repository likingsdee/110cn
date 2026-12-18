using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MySqlConnector;

namespace HF100.CloudGateway;

internal static class GatewaySelfTest
{
    internal static async Task RunAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "hf100-gateway-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        await using var fixture = await GatewayMySqlTestDatabase.CreateAsync();
        string database = fixture.ConnectionString;
        await fixture.InitializeSharedAsync();
        const string password = "GatewayTest!Password763";
        string token;
        try
        {
            await using (WebApplication app = GatewayApplication.CreateSelfTest(database))
            {
                await app.StartAsync();
                using HttpClient client = new() { BaseAddress = new Uri(app.Urls.Single()) };
                using HttpResponseMessage information = await client.GetAsync("/api/v1/info");
                using JsonDocument info = JsonDocument.Parse(await information.Content.ReadAsStringAsync());
                Check(information.IsSuccessStatusCode && !info.RootElement.GetProperty("adapterReady").GetBoolean(), "adapter status");

                using HttpResponseMessage registered = await client.PostAsJsonAsync("/api/v1/register", new { account = "Player_123", password });
                using JsonDocument registration = JsonDocument.Parse(await registered.Content.ReadAsStringAsync());
                Check(registered.IsSuccessStatusCode, "registration");
                string mid = registration.RootElement.GetProperty("accountMid").GetString()!;
                Check(uint.TryParse(mid, out uint value) && value > 0, "numeric account MID");

                using HttpResponseMessage duplicate = await client.PostAsJsonAsync("/api/v1/register", new { account = "PLAYER_123", password });
                Check(duplicate.StatusCode == HttpStatusCode.Conflict, "normalized duplicate rejection");
                using HttpResponseMessage wrong = await client.PostAsJsonAsync("/api/v1/login", new { account = "player_123", password = "WrongPassword!123" });
                Check(wrong.StatusCode == HttpStatusCode.Unauthorized, "wrong password rejection");
                using HttpResponseMessage unknown = await client.PostAsJsonAsync("/api/v1/login", new { account = "missing_user", password });
                Check(unknown.StatusCode == HttpStatusCode.Unauthorized, "unknown account rejection");
                using HttpResponseMessage loggedIn = await client.PostAsJsonAsync("/api/v1/login", new { account = "PLAYER_123", password });
                using JsonDocument login = JsonDocument.Parse(await loggedIn.Content.ReadAsStringAsync());
                Check(loggedIn.IsSuccessStatusCode && login.RootElement.GetProperty("accountMid").GetString() == mid, "correct password and case normalization");
                token = login.RootElement.GetProperty("token").GetString()!;
                Check(Convert.FromHexString(token).Length == 32, "256-bit session token");
                DateTimeOffset expiry = login.RootElement.GetProperty("expiresUtc").GetDateTimeOffset();
                Check(expiry > DateTimeOffset.UtcNow.AddHours(11) && expiry <= DateTimeOffset.UtcNow.AddHours(12), "12-hour session expiry");
                using HttpResponseMessage launch = await client.PostAsJsonAsync("/api/v1/launch", new { token });
                using JsonDocument failure = JsonDocument.Parse(await launch.Content.ReadAsStringAsync());
                Check(launch.StatusCode == HttpStatusCode.ServiceUnavailable && failure.RootElement.GetProperty("code").GetString() == "GameAdapterUnavailable", "launch requires game adapter");
                using HttpResponseMessage invalidToken = await client.PostAsJsonAsync("/api/v1/launch", new { token = new string('0', 64) });
                Check(invalidToken.StatusCode == HttpStatusCode.Unauthorized, "launch requires authenticated token");
                using HttpResponseMessage invalidAccount = await client.PostAsJsonAsync("/api/v1/register", new { account = "bad account", password });
                Check(invalidAccount.StatusCode == HttpStatusCode.BadRequest, "account validation");
                using HttpResponseMessage shortPassword = await client.PostAsJsonAsync("/api/v1/register", new { account = "valid_user", password = "short" });
                Check(shortPassword.StatusCode == HttpStatusCode.BadRequest, "password validation");
                using HttpRequestMessage oversized = new(HttpMethod.Post, "/api/v1/login") { Content = new StringContent(new string('x', 17 * 1024), System.Text.Encoding.UTF8, "application/json") };
                using HttpResponseMessage rejected = await client.SendAsync(oversized);
                Check(rejected.StatusCode == HttpStatusCode.RequestEntityTooLarge, "request size limit");
                await app.StopAsync();
            }

            await using (WebApplication restarted = GatewayApplication.CreateSelfTest(database))
            {
                await restarted.StartAsync();
                using HttpClient client = new() { BaseAddress = new Uri(restarted.Urls.Single()) };
                using HttpResponseMessage persisted = await client.PostAsJsonAsync("/api/v1/login", new { account = "player_123", password });
                Check(persisted.IsSuccessStatusCode, "account persistence after restart");
                using HttpResponseMessage oldToken = await client.PostAsJsonAsync("/api/v1/launch", new { token });
                Check(oldToken.StatusCode == HttpStatusCode.Unauthorized, "sessions invalidated after restart");
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    using HttpResponseMessage response = await client.PostAsJsonAsync("/api/v1/login", new { account = "player_123", password = "WrongPassword!123" });
                    if (attempt == 19)
                        Check(response.StatusCode == HttpStatusCode.TooManyRequests, "login rate limiting");
                }
                await restarted.StopAsync();
            }

            await AccountStoreSelfTest.RunAsync(directory);
            await CheckHttpsAsync(directory,fixture);
            await GameTunnelSelfTest.RunAsync(directory);
            Console.WriteLine("PASS: MySQL-backed gateway registration, normalization, persistence, credentials, tokens, adapter readiness, body limit, rate limiting and production HTTPS configuration.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task CheckHttpsAsync(string directory,GatewayMySqlTestDatabase database)
    {
        Guid gameDatabaseId=database.DatabaseId??throw new InvalidOperationException("The shared test game database is not initialized.");
        string[] variables = ["HF100_GATEWAY_CERTIFICATE", "HF100_GATEWAY_CERTIFICATE_PASSWORD", "HF100_GATEWAY_URLS",
            "HF100_GATEWAY_MYSQL_CONNECTION", "HF100_GATEWAY_MYSQL_MAINTENANCE_CONNECTION",
            "HF100_GATEWAY_MYSQL_SERVER_UUID", "S9A1_CLOUD_TUNNEL_KEY", "HF100_GATEWAY_GAME_ROOT",
            "S9A1_MYSQL_RUNTIME_CONNECTION", "S9A1_MYSQL_MAINTENANCE_CONNECTION"];
        string?[] previous = variables.Select(Environment.GetEnvironmentVariable).ToArray();
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        string certificatePath = Path.Combine(directory, "selftest-only.pfx");
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, password));
        try
        {
            Environment.SetEnvironmentVariable(variables[0], certificatePath);
            Environment.SetEnvironmentVariable(variables[1], password);
            Environment.SetEnvironmentVariable(variables[2], "http://0.0.0.0:7443");
            Environment.SetEnvironmentVariable(variables[3], null);
            Environment.SetEnvironmentVariable(variables[4], null);
            Environment.SetEnvironmentVariable(variables[5], null);
            Environment.SetEnvironmentVariable(variables[6], null);
            string gameRoot=Path.Combine(directory,"shared-game");
            Directory.CreateDirectory(Path.Combine(gameRoot,"config"));
            File.WriteAllText(Path.Combine(gameRoot,"config","server.json"),"{\"Storage\":{\"Provider\":\"MySql\"}}");
            string localPath=Path.Combine(gameRoot,"config","local.json");
            void WriteIdentity(Guid id)=>File.WriteAllText(localPath,JsonSerializer.Serialize(new
            {
                Storage=new {MySql=new {Database=database.Schema,ServerUuid=database.ExpectedServerUuid,DatabaseId=id.ToString("D")}}
            }));
            WriteIdentity(gameDatabaseId);
            Environment.SetEnvironmentVariable(variables[7],gameRoot);
            Environment.SetEnvironmentVariable(variables[8],database.ConnectionString);
            Environment.SetEnvironmentVariable(variables[9],database.ConnectionString);
            bool refused = false;
            try
            {
                await using WebApplication ignored = GatewayApplication.Create([]);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("HTTPS", StringComparison.Ordinal))
            {
                refused = true;
            }
            Check(refused, "production refuses public HTTP configuration");
            Environment.SetEnvironmentVariable(variables[2], "https://127.0.0.1:0");
            WriteIdentity(Guid.NewGuid());
            bool wrongDatabaseRejected=false;
            try { await using WebApplication ignored=GatewayApplication.Create([]); }
            catch(InvalidDataException){wrongDatabaseRejected=true;}
            Check(wrongDatabaseRejected,"production rejects a different game DatabaseId");
            WriteIdentity(gameDatabaseId);
            await using WebApplication app = GatewayApplication.Create([]);
            await app.StartAsync();
            using HttpClientHandler handler = new();
            // This certificate pin applies only to this temporary local test server.
            handler.ServerCertificateCustomValidationCallback = (_, received, _, _) => received?.Thumbprint == certificate.Thumbprint;
            using HttpClient client = new(handler) { BaseAddress = app.Urls.Select(address => new Uri(address)).Single(address => address.Scheme == Uri.UriSchemeHttps) };
            using HttpResponseMessage response = await client.GetAsync("/api/v1/info");
            Check(response.IsSuccessStatusCode && client.BaseAddress.Scheme == "https", "production HTTPS uses the shared game connection and identity");
            long before=await AccountCountAsync(database.ConnectionString);
            await database.StopWriterAsync();
            using(HttpResponseMessage unavailable=await client.PostAsJsonAsync("/api/v1/register",
                new {account="stopped_host_user",password="StoppedHostTest!876"}))
                Check(unavailable.StatusCode==HttpStatusCode.ServiceUnavailable,"registration reports 503 when the shared game Host is stopped");
            Check(await AccountCountAsync(database.ConnectionString)==before,"stopped-Host registration does not create a credential row");
            await database.StartWriterAsync();
            using(HttpResponseMessage resumed=await client.PostAsJsonAsync("/api/v1/register",
                new {account="stopped_host_user",password="StoppedHostTest!876"}))
                Check(resumed.IsSuccessStatusCode,"registration resumes under the shared game Host writer lease");
            await app.StopAsync();
        }
        finally
        {
            for (int index = 0; index < variables.Length; index++)
                Environment.SetEnvironmentVariable(variables[index], previous[index]);
        }
    }

    private static async Task<long> AccountCountAsync(string connectionString)
    {
        await using var connection=new MySqlConnection(connectionString);
        await connection.OpenAsync();
        using var command=connection.CreateCommand();
        command.CommandText="SELECT COUNT(*) FROM accounts";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("FAIL: " + name);
    }
}
