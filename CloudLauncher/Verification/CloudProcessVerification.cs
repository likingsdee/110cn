using System.Diagnostics;
using System.Reflection;
using DNF100.CloudLauncher;

internal static class CloudProcessVerification
{
    internal static async Task VerifyAsync(Action<bool, string> check, bool verifyElevation = false)
    {
        // The synthetic apphost only waits for a release file. No game is started.
        string directory = Path.Combine(AppContext.BaseDirectory, "direct-process-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string ready = Path.Combine(directory, "fixture.ready"), release = Path.Combine(directory, "fixture.release");
        string stem = Path.GetFileNameWithoutExtension(typeof(CloudProcessVerification).Assembly.Location);
        foreach (string suffix in new[] { ".dll", ".deps.json", ".runtimeconfig.json" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, stem + suffix), Path.Combine(directory, stem + suffix));
        string executable = Path.Combine(directory, "DNF.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, stem + ".exe"), executable);
        NativeCloudLaunch.EnsureClientIdle(directory);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = verifyElevation, Verb = verifyElevation ? "runas" : "",
            CreateNoWindow = !verifyElevation, WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string value in new[] { "--elevated-process-fixture", ready, release }) start.ArgumentList.Add(value);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Synthetic process fixture did not start.");
        Task? observing = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(ready)) await Task.Delay(25, deadline.Token);
            var backend = new CloudBackend(Path.Combine(directory, "settings.json"));
            backend.SaveSettings(backend.Settings with { ClientDirectory = directory, ServerUrl = "https://127.0.0.1:1" });
            var restarted = new CloudBackend(Path.Combine(directory, "settings.json"));
            bool blocked = false;
            try { await restarted.UpdateAsync(new Progress<UpdateProgress>(_ => { }), deadline.Token); }
            catch (IOException) { blocked = true; }
            check(blocked && !restarted.HasActiveGame && !child.HasExited,
                "a restarted desktop rejects updates while the verified client-directory process is alive");
            typeof(CloudBackend).GetField("activeGame", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(backend, 2);
            var method = typeof(CloudBackend).GetMethod("ObserveGameAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            observing = (Task)method.Invoke(backend, [Process.GetProcessById(child.Id), new Progress<string>(_ => { })])!;
            check(!observing.IsCompleted && backend.HasActiveGame && !child.HasExited,
                "optional desktop observation has no transport prerequisite and leaves the child running");
            File.WriteAllText(release, "exit");
            await child.WaitForExitAsync(deadline.Token);
            await observing.WaitAsync(deadline.Token);
            check(!backend.HasActiveGame, "optional observer releases only its process state after child exit");
            NativeCloudLaunch.EnsureClientIdle(directory);
            check(true, "client-directory update exclusion releases after the owned process exits");
        }
        finally
        {
            File.WriteAllText(release, "exit");
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await child.WaitForExitAsync(cleanup.Token);
            if (observing is not null) try { await observing.WaitAsync(cleanup.Token); } catch { /* original assertion remains authoritative */ }
            string resolved = Path.GetFullPath(directory);
            if (!resolved.StartsWith(Path.GetFullPath(AppContext.BaseDirectory) + "direct-process-", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Synthetic process cleanup escaped its owned output.");
            Directory.Delete(resolved, true);
        }
    }
}
