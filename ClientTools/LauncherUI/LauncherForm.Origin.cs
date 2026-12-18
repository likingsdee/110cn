using System.Diagnostics;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private OriginUpdateReport origin = new();
    private string originReportPath = "";
    private bool originChecking;
    private bool originCheckBlocksLaunch;
    private CancellationTokenSource? originCheckCancellation;
    private readonly System.Windows.Forms.Timer originTimer = new() { Interval = 1000 };
    private DateTimeOffset originStarted;
    private int originElapsedSeconds;
    private OriginSyncForm? originWindow;

    private async Task OpenOriginWindowAsync()
    {
        if (originWindow is { IsDisposed: false })
        {
            if (originWindow.WindowState == FormWindowState.Minimized) originWindow.WindowState = FormWindowState.Normal;
            originWindow.Activate();
            return;
        }
        var window = new OriginSyncForm();
        originWindow = window;
        window.FormClosed += (_, _) => { if (ReferenceEquals(originWindow, window)) originWindow = null; };
        window.Show(this);
        try { await window.InitializeAsync(view.CoreWebView2.Environment, uiPath, OnOriginWindowMessage); }
        catch (Exception error)
        {
            if (!window.IsDisposed) { window.Close(); Reply("error", "同步窗口初始化失败：" + error.Message); }
        }
    }

    private async void OnOriginWindowMessage(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            switch (Read(doc.RootElement, "action"))
            {
                case "sync-ready": SendPanelState(); break;
                case "sync-check": await CheckOriginAsync(fetch: true); break;
                case "sync-apply": if (SourceMode) await LaunchGameAsync(syncOrigin: true); break;
                case "sync-cancel": originCheckCancellation?.Cancel(); break;
            }
        }
        catch (Exception error) { Reply("error", error.Message); }
    }

    private void StartOriginMonitor()
    {
        originStarted = DateTimeOffset.UtcNow;
        originElapsedSeconds = 0;
        originTimer.Start();
    }

    private void RefreshOriginReport()
    {
        if (IsDisposed || Disposing) return;
        if (!string.IsNullOrEmpty(originReportPath) && File.Exists(originReportPath))
        {
            try
            {
                origin = JsonSerializer.Deserialize<OriginUpdateReport>(File.ReadAllText(originReportPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? origin;
            }
            catch (IOException) { } // Atomic replacement may overlap a poll.
            catch (JsonException) { }
        }
        if (originTimer.Enabled) originElapsedSeconds = (int)(DateTimeOffset.UtcNow - originStarted).TotalSeconds;
        if (originChecking && originCheckBlocksLaunch || syncingOrigin) stage = origin.Stage;
        SendPanelState();
        SendState();
    }

    private void FinishOriginMonitor(int exitCode)
    {
        if (IsDisposed || Disposing) return;
        RefreshOriginReport();
        originTimer.Stop();
        if (exitCode != 0 && string.IsNullOrEmpty(origin.Error))
        {
            origin.State = "Failed";
            origin.Stage = "操作失败";
            origin.Error = "更新进程未完成，请重试或查看本地启动日志。";
        }
    }

    private async Task CheckOriginAsync(bool fetch)
    {
        if (busy || originChecking || !SourceMode) return;
        if (fetch) busy = true;
        originCheckBlocksLaunch = fetch;
        originChecking = true;
        // Each checked plan has its own receipt; a completed sync remains reviewable.
        originReportPath = Path.Combine(root, "Work", "OriginSync", Guid.NewGuid().ToString("N"), "sync.json");
        origin = new OriginUpdateReport { Current = origin.Current, Stage = fetch ? "连接 origin，检查更新" : "读取当前 HEAD" };
        StartOriginMonitor(); SendState(); SendPanelState();
        originCheckCancellation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                Path.Combine(root, "Tool", "Check-OriginUpdate.ps1"), "-Root", root, "-ReportPath", originReportPath })
                start.ArgumentList.Add(arg);
            if (fetch) start.ArgumentList.Add("-Fetch");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动更新检查。");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(originCheckCancellation.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                _ = await stdout; _ = await stderr;
                throw;
            }
            _ = await stdout;
            var error = await stderr;
            RefreshOriginReport();
            if (process.ExitCode != 0 && string.IsNullOrEmpty(origin.Error)) origin.Error = error;
            FinishOriginMonitor(process.ExitCode);
        }
        catch (Exception error)
        {
            origin.State = "Failed"; origin.Stage = error is OperationCanceledException ? "检查已取消" : "检查失败";
            origin.Error = error is OperationCanceledException ? "未修改本地代码，可重新检查。" : error.Message;
        }
        finally
        {
            if (!IsDisposed && !Disposing) originTimer.Stop();
            originChecking = false; originCheckBlocksLaunch = false; if (fetch) busy = false;
            originCheckCancellation.Dispose(); originCheckCancellation = null;
            if (!IsDisposed && !Disposing) { SendState(); SendPanelState(); }
        }
    }
}
