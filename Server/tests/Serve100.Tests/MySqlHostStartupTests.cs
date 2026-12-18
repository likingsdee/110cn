using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MySqlConnector;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlHostStartupTests
{
    private const string SecretVariable = "S9A1_MYSQL_HOST_FIXTURE";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Host rejects SQLite, wrong MySQL identity, unavailable credentials and duplicate startup",
            () => StartAndStop(loseOwnership: false));
        yield return ("Host removes readiness and drains its TCP service when it loses its MySQL writer lock",
            () => StartAndStop(loseOwnership: true));
    }

    private static async Task StartAndStop(bool loseOwnership)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = timeout.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], token);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var activate = db.CreateCommand();
            activate.CommandText = "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";
            await activate.ExecuteNonQueryAsync(token);
        }
        var (configuration, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        string secret = new MySqlConnectionStringBuilder(configuration) { Database = fixture.Schema }.ConnectionString;
        string root = Path.Combine(Program.Work, "mysql-host", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        using var pvf = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Program.Fixtures, "SyntheticPvf.json"), token));
        var resource = pvf.RootElement;
        await File.WriteAllBytesAsync(Path.Combine(root, "synthetic.pvf"),
            Convert.FromHexString(resource.GetProperty("RawHex").GetString()!), token);
        string serverFile = Path.Combine(root, "config", "server.json");
        string readyFile = ClientLaunchPreparation.ReadyPath(root);
        string stopFile = Path.Combine(root, "runtime", "stop.request");

        if (!loseOwnership)
        {
            await WriteConfig(new { Provider = "MySql", Database = "runtime/data/legacy.db" });
            await ExpectRejection("SQLite storage settings");
            await WriteConfig(Storage(Guid.NewGuid()));
            await ExpectRejection("has not been activated");
            await WriteConfig(Storage(state.DatabaseId));
            string wrongSecret = new MySqlConnectionStringBuilder(secret) { Password = Guid.NewGuid().ToString("N") }.ConnectionString;
            await ExpectRejection("MySQL connection or identity check failed", wrongSecret);
            await ExpectRejection("configured MySQL logical database differs from the reviewed backup",
                reviewed: (Guid.NewGuid(), 0));
        }

        await WriteConfig(Storage(state.DatabaseId));
        using var process = Start(root, secret, loseOwnership ? null : (state.DatabaseId, 0L));
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            while (!File.Exists(readyFile) && !process.HasExited)
                await Task.Delay(50, token);
            Check.True(!process.HasExited, "The MySQL-backed Host exited before publishing readiness.");
            string readyText = await File.ReadAllTextAsync(readyFile, token);
            while (string.IsNullOrWhiteSpace(readyText) && !process.HasExited)
            {
                await Task.Delay(25, token);
                readyText = await File.ReadAllTextAsync(readyFile, token);
            }
            using var ready = JsonDocument.Parse(readyText);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ready.RootElement.GetProperty("GamePort").GetInt32(), token);
            client.Close();
            if (loseOwnership)
            {
                await using var db = await fixture.Factory.OpenAsync(token);
                var active = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
                Check.True(active is { DatabaseId: var activeId, WriterConnection: > 0 } && activeId == state.DatabaseId);
                ulong holder = active!.WriterConnection!.Value;
                using var kill = db.CreateCommand();
                kill.CommandText = FormattableString.Invariant($"KILL CONNECTION {holder}");
                await kill.ExecuteNonQueryAsync(token);
            }
            else
            {
                string competitorRoot = Path.Combine(root, "competitor");
                Directory.CreateDirectory(Path.Combine(competitorRoot, "config"));
                File.Copy(serverFile, Path.Combine(competitorRoot, "config", "server.json"));
                File.Copy(Path.Combine(root, "synthetic.pvf"), Path.Combine(competitorRoot, "synthetic.pvf"));
                await ExpectRejection("Another process holds the S9A1 MySQL schema or writer lock", launchRoot: competitorRoot);
                Check.Equal(readyText, await File.ReadAllTextAsync(readyFile, token));
                Check.True(!process.HasExited);
                await File.WriteAllTextAsync(stopFile, "stop", token);
            }
            await process.WaitForExitAsync(token);
            Check.Equal(loseOwnership ? 1 : 0, process.ExitCode);
            Check.True(!File.Exists(readyFile));
            Check.True(!Directory.Exists(Path.Combine(root, "runtime", "data")));
            if (!loseOwnership)
                await ExpectRejection("MySQL writer generation has advanced since the reviewed backup",
                    reviewed: (state.DatabaseId, 0));
            string output = await stdout;
            if (loseOwnership)
                Check.True(output.Contains("MySqlWriterOwnershipLost", StringComparison.Ordinal));
            Check.True(!output.Contains(secret, StringComparison.Ordinal));
            Check.True(!(await stderr).Contains(secret, StringComparison.Ordinal));
        }
        finally { await StopFixtureProcess(process); }

        object Storage(Guid id) => new
        {
            Provider = "MySql",
            MySql = new
            {
                Database = fixture.Schema,
                ServerUuid = fixture.Factory.ServerUuid,
                DatabaseId = id,
                ConnectionStringEnvironmentVariable = SecretVariable
            }
        };

        Task WriteConfig(object storage) => File.WriteAllTextAsync(serverFile, JsonSerializer.Serialize(new
        {
            Storage = storage,
            Server = new { Address = "127.0.0.1", ChannelPort = 0, GamePort = 0 },
            Resources = new { Pvf = "synthetic.pvf", Probe = resource.GetProperty("ResourcePath").GetString() },
            Diagnostics = new { Frames = "runtime/logs/frames.jsonl" },
            Lifecycle = new { StopFile = "runtime/stop.request" }
        }), token);

        async Task ExpectRejection(string reason, string? credential = null, string? launchRoot = null,
            (Guid DatabaseId, long Generation)? reviewed = null)
        {
            string attempted = credential ?? secret;
            string target = launchRoot ?? root;
            using var rejected = Start(target, attempted, reviewed);
            var error = rejected.StandardError.ReadToEndAsync(token);
            var output = rejected.StandardOutput.ReadToEndAsync(token);
            try
            {
                await rejected.WaitForExitAsync(token);
                Check.Equal(1, rejected.ExitCode);
                Check.True((await error).Contains(reason, StringComparison.Ordinal));
                Check.True(!(await error).Contains(attempted, StringComparison.Ordinal));
                Check.True(!(await output).Contains(attempted, StringComparison.Ordinal));
                Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(target)));
            }
            finally { await StopFixtureProcess(rejected); }
        }
    }

    internal static string HostAssemblyPath
    {
        get
        {
            string configuration = Program.Build.Source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
            return Path.Combine(Program.Root, "artifacts", "bin", "Serve100.Host", configuration, "Serve100.Host.dll");
        }
    }

    internal static async Task StartReviewedAsync(MySqlTestDatabase fixture, Guid databaseId, string markerSha256,
        CancellationToken token)
    {
        var (configuration, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
        string secret = new MySqlConnectionStringBuilder(configuration) { Database = fixture.Schema }.ConnectionString;
        string root = Path.Combine(Program.Work, "mysql-reviewed-host", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        using var pvf = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Program.Fixtures, "SyntheticPvf.json"), token));
        await File.WriteAllBytesAsync(Path.Combine(root, "synthetic.pvf"),
            Convert.FromHexString(pvf.RootElement.GetProperty("RawHex").GetString()!), token);
        await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        {
            Storage = new
            {
                Provider = "MySql",
                MySql = new { Database = fixture.Schema, fixture.Factory.ServerUuid, DatabaseId = databaseId, ConnectionStringEnvironmentVariable = SecretVariable }
            },
            Server = new { Address = "127.0.0.1", ChannelPort = 0, GamePort = 0 },
            Resources = new { Pvf = "synthetic.pvf", Probe = pvf.RootElement.GetProperty("ResourcePath").GetString() },
            Diagnostics = new { Frames = "runtime/logs/frames.jsonl" },
            Lifecycle = new { StopFile = "runtime/stop.request" }
        }), token);

        using var process = Start(root, secret, (databaseId, 1), markerSha256);
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        string readyFile = ClientLaunchPreparation.ReadyPath(root);
        try
        {
            while (!File.Exists(readyFile) && !process.HasExited)
                await Task.Delay(50, token);
            Check.True(!process.HasExited, "Reviewed Host exited before readiness.");
            await File.WriteAllTextAsync(Path.Combine(root, "runtime", "stop.request"), "stop", token);
            await process.WaitForExitAsync(token);
            Check.Equal(0, process.ExitCode);
            Check.True(!File.Exists(readyFile));
            Check.True(!(await stdout).Contains(secret, StringComparison.Ordinal));
            Check.True(!(await stderr).Contains(secret, StringComparison.Ordinal));
        }
        finally { await StopFixtureProcess(process); }
    }

    private static Process Start(string root, string secret, (Guid DatabaseId, long Generation)? reviewed = null,
        string? activationMarkerSha256 = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string key in start.Environment.Keys.Where(x =>
            x.StartsWith(EffectiveConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment[SecretVariable] = secret;
        start.ArgumentList.Add(HostAssemblyPath);
        start.ArgumentList.Add("--root");
        start.ArgumentList.Add(root);
        if (reviewed is { } storage)
        {
            start.ArgumentList.Add("--expected-storage");
            start.ArgumentList.Add(storage.DatabaseId.ToString("D"));
            start.ArgumentList.Add(storage.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (activationMarkerSha256 is not null)
        {
            start.ArgumentList.Add("--expected-activation");
            start.ArgumentList.Add(activationMarkerSha256);
        }
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start the isolated MySQL Host fixture.");
    }

    private static async Task StopFixtureProcess(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }
}
