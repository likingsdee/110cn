using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DNF100.CloudLauncher;

internal static class LauncherHandoffVerification
{
    // Register before the verification program's normal dispatch. These modes
    // exist only in the independent verification executable, never in the UI.
    internal static async Task<bool> TryRunFixtureAsync(string[] args)
    {
        if (args is ["--launcher-update-complete", _])
        {
            bool accepted = LauncherUpdateHandoff.TryReadCompletion(args, out string message);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "reopened.txt"), accepted ? message : "REJECTED");
            return true;
        }
        if (args is not ["--handoff-parent", string candidate, string hash, string ready, string release, string timeout])
            return false;
        try
        {
            var result = await LauncherUpdateHandoff.BeginAsync(candidate, hash, default,
                TimeSpan.FromSeconds(int.Parse(timeout, System.Globalization.CultureInfo.InvariantCulture)));
            File.WriteAllText(ready, result.ReceiptPath);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(release)) await Task.Delay(25, deadline.Token);
        }
        catch (Exception error)
        {
            File.WriteAllText(ready, "ERROR:" + error.Message);
            Environment.ExitCode = 2;
        }
        return true;
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows handoff verification required.");
        string self = Environment.ProcessPath!;
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Publish and execute the verification apphost as a single file.");
        string root = Path.Combine(Path.GetTempPath(), "DNF100-Handoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await SuccessAsync();
            await TimeoutAsync();
            await BadHashAsync();
            await TamperedRequestAsync("ParentId", Environment.ProcessId);
            await TamperedRequestAsync("ParentStartTicks", 0L);
            await TamperedRequestAsync("TargetName", "unrelated.exe");
            await LockedTargetAsync();
            OwnCleanup();
        }
        finally
        {
            // This is a newly created test-only directory, after all owned
            // fixture/helper processes have exited. Never touch a real launcher.
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        async Task SuccessAsync()
        {
            var f = Fixture("success");
            using var parent = StartParent(f, 8);
            string receipt = await ReadyAsync(f);
            check(Hash(f.Target) == Hash(self), "handoff READY preserves the running original executable");
            File.WriteAllText(f.Release, "exit");
            await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await WaitAsync(() => File.Exists(Path.Combine(f.Directory, "reopened.txt")));
            check(Hash(f.Target) == f.NewHash, "real parent exit atomically installs the complete candidate bytes");
            check(File.Exists(Path.Combine(f.Stage, "rollback.exe")) && Hash(Path.Combine(f.Stage, "rollback.exe")) == Hash(self),
                "handoff preserves this transaction's original executable rollback");
            check(File.ReadAllText(Path.Combine(f.Directory, "reopened.txt")).Contains("更新", StringComparison.Ordinal),
                "replacement restarts using the fixed completion receipt arguments");
            await HelperExitedAsync(receipt);
        }

        async Task TimeoutAsync()
        {
            var f = Fixture("timeout");
            using var parent = StartParent(f, 1);
            string receipt = await ReadyAsync(f);
            try
            {
                await WaitAsync(() => File.Exists(receipt));
                await HelperExitedAsync(receipt);
                check(!parent.HasExited && Hash(f.Target) == Hash(self), "a parent that does not exit is never killed or replaced");
                check(!File.Exists(Path.Combine(f.Directory, "reopened.txt")), "timeout never launches a second launcher");
                check(File.ReadAllText(receipt).Contains("TimedOut", StringComparison.Ordinal), "parent timeout writes a readable terminal receipt");
            }
            finally { File.WriteAllText(f.Release, "exit"); await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        }

        async Task BadHashAsync()
        {
            var f = Fixture("bad-hash");
            using var parent = StartParent(f with { NewHash = new string('0', 64) }, 2);
            await WaitAsync(() => File.Exists(f.Ready));
            await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            check(File.ReadAllText(f.Ready).StartsWith("ERROR:", StringComparison.Ordinal) && Hash(f.Target) == Hash(self),
                "bad candidate hash rejects before parent shutdown or replacement");
        }

        async Task TamperedRequestAsync(string property, object value)
        {
            var f = Fixture("tamper-" + property);
            using var parent = StartParent(f, 1);
            string receipt = await ReadyAsync(f);
            try
            {
                await WaitAsync(() => File.Exists(receipt));
                await HelperExitedAsync(receipt);
                string request = Path.Combine(f.Stage, "handoff.json");
                var json = JsonNode.Parse(File.ReadAllText(request))!.AsObject();
                json[property] = JsonSerializerNode(value);
                File.WriteAllText(request, json.ToJsonString());
                string nonce = json["Nonce"]!.GetValue<string>();
                var start = new ProcessStartInfo(f.Candidate) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                foreach (string arg in new[] { "--apply-launcher-update", Path.GetFileName(f.Stage), nonce }) start.ArgumentList.Add(arg);
                using var rejected = Process.Start(start)!;
                await rejected.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                check(!parent.HasExited && rejected.ExitCode != 0 && Hash(f.Target) == Hash(self),
                    "live parent helper rejects mismatched " + property + " without touching original");
            }
            finally { File.WriteAllText(f.Release, "exit"); await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        }

        async Task LockedTargetAsync()
        {
            var f = Fixture("locked-target");
            using var parent = StartParent(f, 8);
            string receipt = await ReadyAsync(f);
            using (var occupied = new FileStream(f.Target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                File.WriteAllText(f.Release, "exit");
                await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                await WaitAsync(() => File.Exists(receipt) && File.ReadAllText(receipt).Contains("Failed", StringComparison.Ordinal));
                await HelperExitedAsync(receipt);
                check(Hash(f.Target) == Hash(self) && !File.Exists(Path.Combine(f.Directory, "reopened.txt")),
                    "actual File.Replace sharing failure preserves original and never restarts");
            }
        }

        void OwnCleanup()
        {
            string stage = LauncherUpdateHandoff.CreateStagingDirectory();
            string candidate = Path.Combine(stage, "candidate.exe");
            File.Copy(self, candidate);
            File.WriteAllText(Path.Combine(stage, "unrelated.txt"), "preserve");
            check(!LauncherUpdateHandoff.CancelStagedCandidate(candidate) && File.Exists(candidate),
                "candidate cancellation preserves directories containing unknown content");
            File.Delete(Path.Combine(stage, "unrelated.txt"));
            check(LauncherUpdateHandoff.CancelStagedCandidate(candidate) && !Directory.Exists(stage),
                "candidate cancellation removes only its owned fixed staging files");
        }

        FixtureFiles Fixture(string name)
        {
            string directory = Path.Combine(root, name);
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, "launcher.exe");
            File.Copy(self, target);
            string stage = Path.Combine(directory, ".dnf100-launcher-updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            string candidate = Path.Combine(stage, "candidate.exe");
            File.Copy(self, candidate);
            using (var append = new FileStream(candidate, FileMode.Append)) append.Write("DNF100-test-candidate"u8);
            return new(directory, target, stage, candidate, Hash(candidate), Path.Combine(directory, "ready.txt"), Path.Combine(directory, "release.txt"));
        }

        Process StartParent(FixtureFiles f, int seconds)
        {
            var start = new ProcessStartInfo(f.Target) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string arg in new[] { "--handoff-parent", f.Candidate, f.NewHash, f.Ready, f.Release, seconds.ToString() }) start.ArgumentList.Add(arg);
            return Process.Start(start)!;
        }
        async Task<string> ReadyAsync(FixtureFiles f)
        {
            await WaitAsync(() => File.Exists(f.Ready));
            string value = File.ReadAllText(f.Ready);
            check(!value.StartsWith("ERROR:", StringComparison.Ordinal), "verified helper acknowledges READY: " + value);
            return value;
        }
    }

    private static JsonNode? JsonSerializerNode(object value) => System.Text.Json.JsonSerializer.SerializeToNode(value);
    private static string Hash(string file) { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static async Task WaitAsync(Func<bool> predicate)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!predicate()) await Task.Delay(25, deadline.Token);
    }
    private static async Task HelperExitedAsync(string receipt)
    {
        var json = JsonNode.Parse(File.ReadAllText(receipt))!;
        int pid = json["HelperProcessId"]!.GetValue<int>();
        try { using var process = Process.GetProcessById(pid); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (ArgumentException) { }
    }
    private sealed record FixtureFiles(string Directory, string Target, string Stage, string Candidate, string NewHash, string Ready, string Release);
}
