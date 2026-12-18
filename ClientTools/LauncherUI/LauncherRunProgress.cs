using System.Diagnostics;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal sealed record RunProgressReport(int Schema, int Percent, string Stage, string Detail, string State,
    double? BuildSeconds = null, double? StartupSeconds = null, bool BuildReused = false, bool ServerReused = false);

// One bounded status file per launcher instance; the scripts remain the lifecycle owner.
internal sealed class LauncherRunProgress
{
    private readonly Stopwatch elapsed = new();
    private string? path;
    internal bool Active { get; private set; }
    internal RunProgressReport? Report { get; private set; }
    internal object? View => Report is null ? null : new
    {
        percent = Report.Percent, stage = Report.Stage, detail = Report.Detail,
        state = Report.State, active = Active, seconds = (int)elapsed.Elapsed.TotalSeconds,
        buildSeconds = Report.BuildSeconds, startupSeconds = Report.StartupSeconds, buildReused = Report.BuildReused, serverReused = Report.ServerReused
    };
    internal void Cleanup()
    {
        if (Active || path is null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    internal void Clear() { if (!Active) Report = null; }
    internal string Begin(string root)
    {
        path ??= Path.Combine(root, "Work", "LocalRun", "progress", Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        Report = new(1, 0, "准备启动任务", "等待管理员授权和启动脚本响应…", "Running");
        Active = true; elapsed.Restart();
        return path;
    }
    internal void Poll()
    {
        if (!Active || path is null) return;
        try
        {
            var value = JsonSerializer.Deserialize<RunProgressReport>(File.ReadAllText(path));
            if (value is { Schema: 1, Percent: >= 0 and <= 100, Stage: not null, Detail: not null }
                && value.State is "Running" or "Complete" or "Failed" or "Cancelled")
                // 100% requires both script completion and the caller's readiness check.
                Report = value with { Percent = Math.Min(value.Percent, 99) };
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
    }
    internal void Finish(bool success, string message)
    {
        if (!Active) return;
        Poll(); Active = false; elapsed.Stop();
        bool completed = success && Report?.State is not ("Failed" or "Cancelled");
        var previous = Report;
        Report = completed ? new(1, 100, message, "", "Complete")
            : new(1, Math.Min(Report?.Percent ?? 0, 99), Report?.Stage ?? "启动失败",
                Report?.State is "Failed" or "Cancelled" ? Report.Detail : message,
                Report?.State == "Cancelled" ? "Cancelled" : "Failed");
        Report = Report with { BuildSeconds = previous?.BuildSeconds, StartupSeconds = previous?.StartupSeconds, BuildReused = previous?.BuildReused ?? false, ServerReused = previous?.ServerReused ?? false };
    }
}
