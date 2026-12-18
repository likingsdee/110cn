using System.Diagnostics;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private readonly System.Windows.Forms.Timer serverTimer = new() { Interval = 2000 };
    private bool serverUp, serverChanging;
    private readonly LauncherRunProgress runProgress = new();
    private void RefreshServerStatus()
    {
        bool actual = LauncherServerControl.IsReady(root);
        bool game = !SourceMode && LauncherServerControl.IsGameRunning(root, client);
        bool gameChanged = !busy && gameRunning != game;
        if (!busy) gameRunning = game;
        if (runProgress.Active) { runProgress.Poll(); SendState(); }
        if (actual == serverUp && !gameChanged) return;
        serverUp = actual; SendState(); SendPanelState();
    }
    private string BeginRunProgress()
    {
        string path = runProgress.Begin(root); SendState(); return path;
    }
    private async Task SetServerAsync(bool start)
    {
        if (busy || serverChanging) return;
        RefreshServerStatus();
        if (start && serverUp) { Toast("本地服务端已经启动。"); return; }
        busy = serverChanging = true;
        stage = start ? "正在开启本地服务端，首次编译可能需要几分钟…" : "正在关闭服务端并保存数据…";
        SendState();
        string? logPath = null;
        try
        {
            lastOperationLog = logPath = LauncherDiagnostics.CreateLog(root, start ? "开启服务端" : "关闭服务端");
            using var process = Process.Start(LauncherDiagnostics.Capture(LauncherServerControl.Command(root, client, start, startup.ReadyTimeoutSeconds, BeginRunProgress()), logPath))
                ?? throw new InvalidOperationException("无法运行服务端管理入口。");
            await process.WaitForExitAsync();
            RefreshServerStatus();
            if (process.ExitCode != 0 || serverUp != start) throw new InvalidOperationException("服务端状态未达到预期，请查看 Server/runtime/local-server.stderr.log。");
            stage = start ? "本地服务端已就绪" : "本地服务端已关闭";
            runProgress.Finish(true, stage);
            Toast(stage);
        }
        catch (Exception error) { runProgress.Finish(false, error.Message); stage = "服务端操作失败：" + error.Message; ShowOperationFailure(stage, logPath, error); }
        finally { busy = serverChanging = false; RefreshServerStatus(); SendState(); SendPanelState(); }
    }
}
