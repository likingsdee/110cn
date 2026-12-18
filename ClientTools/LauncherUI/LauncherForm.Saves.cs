using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private string selectedBackup = "";
    private object SavesView()
    {
        var config = LocalSaveManagement.Load(root);
        LocalSaveBackup[] backups = [];
        string problem = config.Problem;
        try { backups = LocalSaveManagement.ReadBackups(root); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { problem = "无法读取本机备份目录：" + error.Message; }
        bool available = problem.Length == 0 && !busy && !serverChanging && !gameRunning && !serverUp;
        string target = config.Target is { } t ? $"127.0.0.1:{t.Port} / {t.Database}（隔离演练库）" : "尚未配置隔离演练目标";
        return new { summary = "MySQL 整库一致备份", path = LocalSaveManagement.BackupRoot(root), problem,
            target, rows = backups.Select(b => new { id = b.Id, name = b.Name, time = b.Time, size = b.Size, selected = b.Id == selectedBackup }),
            canBackup = available, canRestore = available && config.Target is not null && backups.Any(b => b.Id == selectedBackup),
            canDelete = false };
    }

    private void ConfigureSaves()
    {
        if (busy || serverChanging) return;
        using var picker = new OpenFileDialog { Title = "选择本机 MySQL 维护配置（不包含密码）", Filter = "维护配置 (*.json)|*.json", CheckFileExists = true };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            LocalSaveManagement.ImportProfile(root, picker.FileName);
            Toast("维护配置已保存；备份使用当前本机存档，演练目标见页面说明。");
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "维护配置未保存", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        SendPanelState();
    }

    private void SelectSave(JsonElement message)
    {
        if (busy) return;
        string id = Read(message, "id");
        if (LocalSaveManagement.ReadBackups(root).Any(b => b.Id == id)) selectedBackup = selectedBackup == id ? "" : id;
        SendPanelState();
    }

    private async Task RunSaveAsync(bool rehearse)
    {
        if (busy || serverChanging) return;
        RefreshServerStatus();
        if (serverUp || gameRunning) { Toast("请先退出游戏并关闭本地服务端，再执行存档维护。"); return; }
        var config = LocalSaveManagement.Load(root);
        if (config.Problem.Length != 0) { Toast(config.Problem); return; }
        var backup = rehearse ? LocalSaveManagement.ReadBackups(root).SingleOrDefault(b => b.Id == selectedBackup) : null;
        if (rehearse)
        {
            if (backup is null || config.Target is null) { Toast("请选择一份备份并配置隔离演练目标。"); return; }
            string prompt = $"将完整快照恢复到隔离空库：\n127.0.0.1:{config.Target.Port}\n{config.Target.Database}\n\n备份：{backup.Name}\n\n演练验证恢复后的完整快照，不切换或覆盖当前玩家存档。目标必须为空且有独立恢复凭据。";
            if (MessageBox.Show(this, prompt, "确认隔离恢复演练", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        }
        busy = true; stage = rehearse ? "正在验证隔离库恢复结果…" : "正在创建本机 MySQL 一致备份…";
        SendState(); SendPanelState();
        Process? process = null;
        string? log = null;
        try
        {
            lastOperationLog = log = LauncherDiagnostics.CreateLog(root, rehearse ? "隔离恢复演练" : "存档备份");
            var command = LocalSaveManagement.Command(root, rehearse ? "Rehearse" : "Backup", config.ProfileSha256, backup);
            process = Process.Start(command) ?? throw new InvalidOperationException("无法启动本机存档维护工具。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(35));
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw new TimeoutException("存档维护超时，未确认成功；隔离演练目标保留供检查。日志：" + log);
            }
            string output = await stdout, error = await stderr;
            await File.WriteAllTextAsync(log, output + Environment.NewLine + error, new UTF8Encoding(false));
            if (process.ExitCode != 0) throw new InvalidOperationException("存档维护未完成。请检查配置、维护凭据和日志；目标库如已有数据，不能再次演练覆盖。");
            using var reply = JsonDocument.Parse(output.Trim());
            var result = reply.RootElement;
            if (result.GetProperty("ChangesCurrentSave").GetBoolean() || result.GetProperty("Mode").GetString() != (rehearse ? "Rehearse" : "Backup"))
                throw new InvalidDataException("维护返回结果不匹配，不能确认成功。");
            if (rehearse)
            {
                if (result.GetProperty("TargetDatabase").GetString() != config.Target!.Database || result.GetProperty("TargetPort").GetInt32() != config.Target.Port
                    || !File.Exists(result.GetProperty("ProofPath").GetString())) throw new InvalidDataException("缺少匹配的隔离恢复验证结果。");
                stage = "隔离恢复演练通过；当前玩家存档未切换。";
            }
            else
            {
                selectedBackup = result.GetProperty("BackupId").GetString()!;
                if (!LocalSaveManagement.ReadBackups(root).Any(b => b.Id == selectedBackup)) throw new InvalidDataException("未找到已完成的备份清单。");
                stage = "本机整库备份已完成。";
            }
            Toast(stage);
        }
        catch (Exception error) { stage = "存档维护未完成"; ShowOperationFailure(stage, log, error); }
        finally { process?.Dispose(); busy = false; RefreshServerStatus(); SendState(); SendPanelState(); }
    }
}
