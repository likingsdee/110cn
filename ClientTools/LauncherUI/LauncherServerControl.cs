using System.Diagnostics;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal static class LauncherServerControl
{
    internal static bool IsGameRunning(string root, string client)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LauncherClientContext.ServerRoot(root), "runtime", "game-session.json")));
            var receipt = doc.RootElement;
            if (receipt.GetProperty("State").GetString() != "Watching") return false;
            var game = receipt.GetProperty("Game");
            string expected = Path.GetFullPath(Path.Combine(client, "DNF.exe"));
            if (!string.Equals(Path.GetFullPath(game.GetProperty("Path").GetString()!), expected, StringComparison.OrdinalIgnoreCase)) return false;
            using var process = Process.GetProcessById(game.GetProperty("ProcessId").GetInt32());
            return !process.HasExited && process.StartTime.ToUniversalTime().ToFileTimeUtc() == game.GetProperty("CreatedFileTime").GetInt64()
                && string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or KeyNotFoundException)
        { return false; }
    }
    internal static bool IsReady(string root)
    {
        try
        {
            string server = Path.GetFullPath(LauncherClientContext.ServerRoot(root));
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(server, "runtime", "next-ready.json")));
            var value = doc.RootElement;
            string host = Path.GetFullPath(value.GetProperty("HostPath").GetString()!);
            if (!host.StartsWith(server + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(host) != "Serve100.Host.dll" || !File.Exists(host)) return false;
            using var process = Process.GetProcessById(value.GetProperty("ProcessId").GetInt32());
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == value.GetProperty("StartedUtcTicks").GetInt64();
        }
        catch (Exception error) when (error is IOException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or KeyNotFoundException)
        { return false; }
    }
    internal static ProcessStartInfo Command(string root, string client, bool start, int timeout, string? progressFile = null)
    {
        string script = Path.Combine(root, "Tool", "Local-Run.ps1");
        if (!File.Exists(script)) throw new InvalidOperationException("此版本缺少独立服务端管理入口。");
        var result = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { WorkingDirectory = root, UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Root", root,
            "-Mode", start ? "Start" : "Stop", "-ServerOnly", "-NonInteractive", "-NoCapture", "-ReadyTimeoutSeconds", timeout.ToString() }) result.ArgumentList.Add(arg);
        if (!string.IsNullOrWhiteSpace(client)) { result.ArgumentList.Add("-ClientDirectory"); result.ArgumentList.Add(client); }
        if (progressFile != null) { result.ArgumentList.Add("-ProgressFile"); result.ArgumentList.Add(progressFile); }
        return result;
    }
}
