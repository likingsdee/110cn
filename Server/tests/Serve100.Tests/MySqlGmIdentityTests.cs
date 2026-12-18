using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlGmIdentityTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM isolates saved intents and operator IPC by logical database identity", IntentIsolation);
        yield return ("GM web checks HTTP guards, a healthy empty roster and changed MySQL identity", () => WebDirectory(false));
        yield return ("Cloud GM web credit resolves account and durably queues exact requests without chat permission", () => WebDirectory(true));
    }

    private static async Task IntentIsolation()
    {
        string root = NewRoot();
        Guid original = Guid.NewGuid(), replacement = Guid.NewGuid();
        var intent = new LocalGmMailGrantCommand("local", 1, 110, 3, Guid.NewGuid(), "Synthetic database identity");
        string resource = new('A', 64);
        var legacy = new LocalGmMailOutbox(root);
        var first = new LocalGmMailOutbox(root, original);
        var second = new LocalGmMailOutbox(root, replacement);
        legacy.Enqueue(intent, resource);
        Check.True(first.Read(intent.OperationId) is null && !second.Pending().Any());
        var frozen = first.Enqueue(intent, resource);
        Check.Equal(original, frozen.DatabaseId);
        Check.Equal(intent, first.Pending().Single().Intent);
        Check.True(second.Read(intent.OperationId) is null);
        string operationFile = intent.OperationId.ToString("N") + ".json";
        string directory = Path.Combine(root, "runtime", "gm-mail-outbox");
        string wrong = Path.Combine(directory, replacement.ToString("N"));
        Directory.CreateDirectory(wrong);
        File.Copy(Path.Combine(directory, original.ToString("N"), operationFile), Path.Combine(wrong, operationFile));
        Check.Throws<InvalidDataException>(() => second.Read(intent.OperationId));
        Check.True(GmWebCommand.SourceIdentity(original, resource) != GmWebCommand.SourceIdentity(replacement, resource));
        Check.True(GmWebCommand.SourceIdentity(original, resource) != GmWebCommand.SourceIdentity(original, new string('B', 64)));
        Check.True(GmWebCommand.CreditSourceIdentity(original) != GmWebCommand.CreditSourceIdentity(replacement));
        Check.True(LocalGmOperatorService.PipeName(root, original) != LocalGmOperatorService.PipeName(root, replacement));
        Check.True(LocalGmOperatorService.PipeName(root, original) != LocalGmOperatorService.PipeName(root));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        {
            Storage = new { Provider = "MySql", MySql = new { DatabaseId = replacement } }
        }));
        Check.Equal(replacement, MySqlRuntimeConfiguration.OperatorDatabaseId(root, replacement.ToString("D")));
        Check.Throws<InvalidOperationException>(() => MySqlRuntimeConfiguration.OperatorDatabaseId(root, original.ToString("D")));

        if (OperatingSystem.IsWindows())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var service = new LocalGmOperatorService(root, new LocalGmPolicy([]),
                NullLogger<LocalGmOperatorService>.Instance, databaseId: original);
            await service.StartAsync(timeout.Token);
            try
            {
                Check.Equal("Forbidden", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, original)).Status);
                Check.Equal("NotConnected", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token, replacement)).Status);
            }
            finally { await service.StopAsync(timeout.Token); }
        }
    }

    private static async Task WebDirectory(bool operators)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        Guid id;
        await using (var db = await fixture.Factory.OpenAsync(token))
            id = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token))!.DatabaseId;
        var (configuration, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        var options = new MySqlConnectionStringBuilder(configuration) { Database = fixture.Schema };

        string root = NewRoot();
        Directory.CreateDirectory(Path.Combine(root, "config"));
        const string environmentName = "S9A1_MYSQL_GM_WEB_FIXTURE";
        await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        {
            Storage = new
            {
                Provider = "MySql",
                MySql = new
                {
                    Database = fixture.Schema,
                    ServerUuid = fixture.Factory.ServerUuid,
                    DatabaseId = id,
                    ConnectionStringEnvironmentVariable = environmentName
                }
            },
            Resources = new { Pvf = "missing.pvf" },
            Gameplay = new { OperatorGmEnabled = operators }
        }), token);

        int port;
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        {
            reservation.Start();
            port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        }
        string build = Program.Build.Source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
        string host = Path.Combine(Program.Root, "artifacts", "bin", "Serve100.Host", build, "Serve100.Host.dll");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string key in start.Environment.Keys.Where(key =>
            key.StartsWith(EffectiveConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment[environmentName] = options.ConnectionString;
        foreach (string arg in new[] { host, "--gm-web", "--root", root, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the isolated GM web fixture.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            string statusText;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (process.HasExited)
                    throw new InvalidOperationException("GM web fixture exited before serving requests.");
                try
                {
                    statusText = await client.GetStringAsync("/api/s9a1/status", token);
                    using var pending = JsonDocument.Parse(statusText);
                    if (pending.RootElement.GetProperty("catalogError").ValueKind == JsonValueKind.String)
                        break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(50, token);
            }
            using var status = JsonDocument.Parse(statusText);
            Check.Equal(id, status.RootElement.GetProperty("databaseId").GetGuid());
            Check.True(!status.RootElement.GetProperty("ready").GetBoolean());
            Check.True(!status.RootElement.GetProperty("serverRunning").GetBoolean());
            string source = status.RootElement.GetProperty("sourceIdentity").GetString()!;
            string creditSource = status.RootElement.GetProperty("creditSourceIdentity").GetString()!;
            Check.Equal(GmWebCommand.CreditSourceIdentity(id), creditSource);
            Check.True(creditSource != source);
            Check.Equal(GmWebCommand.SourceIdentity(id, "missing"), source);
            Check.True(!statusText.Contains(fixture.Schema, StringComparison.Ordinal));
            Check.True(!statusText.Contains(options.Password, StringComparison.Ordinal));
            string webToken = status.RootElement.GetProperty("token").GetString()!;
            string origin = client.BaseAddress!.GetLeftPart(UriPartial.Authority);
            using (var index = await client.GetAsync("/", token))
                Check.Equal(HttpStatusCode.OK, index.StatusCode);
            using (var items = await client.GetAsync("/api/s9a1/items", token))
                Check.Equal(HttpStatusCode.ServiceUnavailable, items.StatusCode);
            using (var empty = await Roles())
            {
                Check.Equal("Ready", empty.RootElement.GetProperty("status").GetString());
                Check.Equal(0, empty.RootElement.GetProperty("characters").GetArrayLength());
            }

            var roster = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
            var template = new LocalCharacterTemplate(0,
                new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), new string('a', 64));
            roster = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(roster, "角色目录", template, 100, token));
            ushort characterId = roster.Characters.Single().Id;
            using (var populated = await Roles())
            {
                var row = populated.RootElement.GetProperty("characters").EnumerateArray().Single();
                Check.Equal("角色目录", row.GetProperty("name").GetString());
                Check.Equal(characterId, row.GetProperty("characterId").GetUInt16());
            }
            var grant = new GmWebGrantRequest(characterId, 110, 1, Guid.NewGuid(), source);
            const string grantPath = "/api/s9a1/grant";
            Check.Equal(HttpStatusCode.BadRequest, await Post("/api/s9a1/credit", new { characterId, amount = 0, requestId = Guid.NewGuid(), sourceIdentity = source }, webToken, origin));
            Check.Equal(HttpStatusCode.Forbidden, await Post(grantPath, grant, webToken, "https://untrusted.example"));
            Check.Equal(HttpStatusCode.Forbidden, await Post(grantPath, grant, null, origin));
            Check.Equal(HttpStatusCode.NotFound, await Post($"/api/characters/{characterId}/items", grant, webToken, origin));
            Check.Equal(HttpStatusCode.BadRequest, await Post(grantPath, new
            {
                grant.CharacterId, grant.TemplateId, grant.Count, RequestId = "bad", grant.SourceIdentity
            }, webToken, origin));
            Check.Equal(HttpStatusCode.BadRequest, await Post(grantPath, grant with { RequestId = Guid.Empty }, webToken, origin));
            Check.Equal(HttpStatusCode.Conflict, await Post(grantPath, grant with { SourceIdentity = new string('A', 64) }, webToken, origin));
            Check.Equal(operators ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden, await Post(grantPath, grant, webToken, origin));
            Check.True(!Directory.Exists(Path.Combine(root, "runtime", "gm-web", "requests")));
            if (operators)
            {
                string? previousEnvironment = Environment.GetEnvironmentVariable(environmentName);
                Environment.SetEnvironmentVariable(environmentName, options.ConnectionString);
                try
                {
                    Directory.CreateDirectory(Path.Combine(root, "runtime"));
                    using var self = Process.GetCurrentProcess();
                    await File.WriteAllTextAsync(Path.Combine(root, "runtime", "next-ready.json"), JsonSerializer.Serialize(new
                    {
                        ProcessId = self.Id, StartedUtcTicks = self.StartTime.ToUniversalTime().Ticks,
                        DatabaseId = id, PvfSha256 = "missing", LocalGmCommands = false
                    }), token);
                    using var service = new LocalGmOperatorService(root, new LocalGmPolicy([], true),
                        NullLogger<LocalGmOperatorService>.Instance, databaseId: id);
                    await service.StartAsync(token);
                    try
                    {
                        using var running = JsonDocument.Parse(await client.GetStringAsync("/api/s9a1/status", token));
                        Check.True(running.RootElement.GetProperty("serverRunning").GetBoolean());
                        Check.True(running.RootElement.GetProperty("operatorEnabled").GetBoolean());
                        var credit = new GmWebCreditRequest(characterId, 12345,
                            Guid.Parse("3157" + characterId.ToString("x4") + Guid.NewGuid().ToString("D")[8..]), creditSource);
                        Check.Equal(HttpStatusCode.Conflict, await Post("/api/s9a1/credit", credit with { SourceIdentity = source }, webToken, origin));
                        foreach (int retry in Enumerable.Range(0, 2))
                        {
                            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/s9a1/credit");
                            request.Headers.Add("Origin", origin); request.Headers.Add("X-GM-Token", webToken);
                            request.Content = new StringContent(JsonSerializer.Serialize(credit), Encoding.UTF8, "application/json");
                            using var response = await client.SendAsync(request, token);
                            Check.Equal(HttpStatusCode.OK, response.StatusCode);
                            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                            Check.True(result.RootElement.GetProperty("success").GetBoolean());
                            Check.True(result.RootElement.GetProperty("queued").GetBoolean());
                            Check.Equal("Queued", result.RootElement.GetProperty("status").GetString());
                        }
                        var pending = new LocalGmWalletOutbox(root, id).Pending().Single();
                        Check.Equal("local", pending.Intent.Account); Check.Equal(credit.Amount, pending.Intent.CeraAmount);
                        Check.Equal(credit.RequestId, pending.Intent.OperationId);
                        Check.Equal(HttpStatusCode.BadRequest, await Post("/api/s9a1/credit", credit with { Amount = 1 }, webToken, origin));
                        Check.Equal(1, new LocalGmWalletOutbox(root, id).Pending().Count());
                        Check.Equal(1, Directory.GetFiles(Path.Combine(root, "runtime", "gm-web", "requests")).Length);
                    }
                    finally { await service.StopAsync(token); }
                }
                finally { Environment.SetEnvironmentVariable(environmentName, previousEnvironment); }
            }
            await using (var db = await fixture.Factory.OpenAsync(token))
            {
                using var count = db.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM local_entry_characters";
                Check.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync(token)));
                using var drift = db.CreateCommand();
                drift.CommandText = "UPDATE s9a1_storage_state SET database_id=@id WHERE singleton=1";
                drift.Parameters.AddWithValue("@id", Guid.NewGuid().ToByteArray());
                await drift.ExecuteNonQueryAsync(token);
            }
            using (var unavailable = await Roles())
            {
                Check.Equal("IdentityMismatch", unavailable.RootElement.GetProperty("status").GetString());
                Check.Equal(0, unavailable.RootElement.GetProperty("characters").GetArrayLength());
            }
            Check.Equal(HttpStatusCode.ServiceUnavailable, await Post(grantPath, grant, webToken, origin));
            Check.Equal(operators, Directory.Exists(Path.Combine(root, "runtime", "gm-web", "requests")));
            Check.True(!Directory.Exists(Path.Combine(root, "runtime", "data")));

            async Task<HttpStatusCode> Post(string path, object value, string? tokenHeader, string requestOrigin)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Add("Origin", requestOrigin);
                if (tokenHeader is not null)
                    request.Headers.Add("X-GM-Token", tokenHeader);
                request.Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, token);
                return response.StatusCode;
            }

            async Task<JsonDocument> Roles() =>
                JsonDocument.Parse(await client.GetStringAsync("/api/s9a1/characters", token));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            foreach (string output in await Task.WhenAll(stdout, stderr))
                Check.True(!output.Contains(options.ConnectionString, StringComparison.Ordinal));
        }
    }

    private static string NewRoot() => Path.Combine(Program.Work, "gm-mysql-identity", Guid.NewGuid().ToString("N"));
}
