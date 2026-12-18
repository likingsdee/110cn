using System.Diagnostics;

namespace S9A1.LauncherUI;

// UI options only describe a handoff; the existing scripts own shutdown,
// preparation, build/deployment, readiness and the actual game processes.
internal sealed record LauncherStartup(string Mode, string? ClientDirectory, bool NoCapture,
    int ReadyTimeoutSeconds, string? StoppedDataBackup)
{
    internal static LauncherStartup Parse(string[] args)
    {
        string Value(string name, string fallback)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0) return fallback;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Missing value: " + name);
            return args[index + 1];
        }
        var mode = Value("--source-mode", "Start");
        if (mode is not ("Start" or "BuildRun")) throw new ArgumentException("Invalid source start mode");
        if (!int.TryParse(Value("--ready-timeout-seconds", "600"), out int timeout) || timeout is < 5 or > 900)
            throw new ArgumentException("Invalid ready timeout");
        return new(mode, Value("--client-directory", ""), args.Contains("--no-capture"), timeout,
            Value("--stopped-data-backup", ""));
    }

    internal ProcessStartInfo CreateCommand(string root, string client, bool syncOrigin = false, string? originPlan = null, string? progressFile = null)
    {
        var source = File.Exists(Path.Combine(root, "Tool", "Local-Run.ps1"));
        var script = source ? Path.Combine(root, "Tool", "Local-Run.ps1")
            : File.Exists(Path.Combine(root, "Start-Game.ps1")) ? Path.Combine(root, "Start-Game.ps1")
            : Path.Combine(root, "Tool", "Release", "Start-Game.ps1");
        if (syncOrigin && !source) throw new InvalidOperationException("Git 同步只支持源码仓库。");
        if (!File.Exists(script)) throw new FileNotFoundException("找不到启动脚本", script);
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(shell) { WorkingDirectory = root, UseShellExecute = true,
            Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", script,
            "-Root", root, "-ClientDirectory", client, "-ReadyTimeoutSeconds", ReadyTimeoutSeconds.ToString(), "-NonInteractive" })
            start.ArgumentList.Add(arg);
        if (progressFile != null) { start.ArgumentList.Add("-ProgressFile"); start.ArgumentList.Add(progressFile); }
        if (source)
        {
            start.ArgumentList.Add("-Mode"); start.ArgumentList.Add(syncOrigin ? "BuildRun" : Mode);
            if (syncOrigin) { start.ArgumentList.Add("-SyncOrigin"); if (!string.IsNullOrEmpty(originPlan)) { start.ArgumentList.Add("-OriginPlan"); start.ArgumentList.Add(originPlan); } }
            if (!syncOrigin) start.ArgumentList.Add("-PreferExistingServer");
            if (NoCapture) start.ArgumentList.Add("-NoCapture");
            if (!string.IsNullOrWhiteSpace(StoppedDataBackup))
            { start.ArgumentList.Add("-StoppedDataBackup"); start.ArgumentList.Add(StoppedDataBackup); }
        }
        return start;
    }
}
