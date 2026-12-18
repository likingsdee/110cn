using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private async Task<bool> EnsureClientAsync(bool explain = false)
    {
        if (LauncherClientContext.ValidationError(client) is null) return true;
        if (explain) MessageBox.Show(this,
            "首次使用需要选择匹配的完整 DNF100 客户端。\n请选择直接包含 DNF.exe、Script.pvf 和 ImagePacks2 的目录。\n不要选择服务端发布包或游戏的上级文件夹。选择后会检查文件；正式启动还会进行版本兼容检查。\n取消后可稍后从设置重新选择。",
            "选择客户端", MessageBoxButtons.OK, MessageBoxIcon.Information);
        await BrowseClientAsync();
        return LauncherClientContext.ValidationError(client) is null;
    }

    private Task BrowseClientAsync()
    {
        if (busy) return Task.CompletedTask;
        using var dialog = new FolderBrowserDialog { Description = "选择匹配的完整 DNF100 客户端根目录（直接包含 DNF.exe、Script.pvf、ImagePacks2）",
            ShowNewFolderButton = false, SelectedPath = Directory.Exists(client) ? client : "" };
        while (dialog.ShowDialog(this) == DialogResult.OK)
        {
            string? error = LauncherClientContext.ValidationError(dialog.SelectedPath);
            if (error is not null) { MessageBox.Show(this, error, "客户端目录无效，请重新选择", MessageBoxButtons.OK, MessageBoxIcon.Warning); continue; }
            client = Path.GetFullPath(dialog.SelectedPath); SaveSettings();
            stage = "客户端文件检查通过，可以启动游戏；GM 资源索引在后台加载。";
            _ = ScanClientResourcesAsync(); SendState(); SendPanelState(); break;
        }
        return Task.CompletedTask;
    }

    private async Task CheckClientAsync()
    {
        if (busy || !await EnsureClientAsync(explain: true)) return;
        Toast("客户端文件检查通过；正在后台刷新 GM 索引，不影响启动游戏。");
        _ = ScanClientResourcesAsync();
    }

    private async Task InitializeCatalogAsync()
    {
        try
        {
            if (await EnsureClientAsync(explain: true)) _ = ScanClientResourcesAsync();
            if (SourceMode) _ = CheckOriginAsync(fetch: false);
        }
        catch (Exception error) { ShowOperationFailure("首次初始化失败：" + error.Message, null, error); }
    }

    private Task ScanClientResourcesAsync()
    {
        if (string.IsNullOrWhiteSpace(client) || IsDisposed || closingAfterScan) return Task.CompletedTask;
        if (!resourceScanTask.IsCompleted && scanningClient == client) return resourceScanTask;
        resourceScanCancellation?.Cancel();
        var previous = resourceScanTask;
        var cancellation = new CancellationTokenSource();
        resourceScanCancellation = cancellation; scanningClient = client;
        gmCatalog = new([]); gmScan = new GmClientScanState { Loading = true, Status = "正在后台校验 PVF 并加载 GM 索引，可以同时启动游戏。" };
        Send(new { type = "gm-results", items = Array.Empty<object>() }); SendState(); SendPanelState();
        resourceScanTask = ScanClientResourcesCoreAsync(client, previous, cancellation);
        return resourceScanTask;
    }

    private async Task ScanClientResourcesCoreAsync(string selectedClient, Task previous, CancellationTokenSource cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        bool Current() => ReferenceEquals(resourceScanCancellation, cancellation) && !IsDisposed && !closingAfterScan;
        try
        {
            await previous;
            timeout.Token.ThrowIfCancellationRequested();
            var host = ResolveHostCommand();
            if (host is null) throw new FileNotFoundException("找不到 Serve100.Host，无法使用共享 PVF 解析器。");
            var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "S9A1", "LauncherUI", "catalogs", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant())))[..24], "gm-catalog.json");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var start = new ProcessStartInfo(host.Value.FileName)
            {
                WorkingDirectory = host.Value.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (host.Value.Dll is not null) start.ArgumentList.Add(host.Value.Dll);
            start.ArgumentList.Add("--gm-index"); start.ArgumentList.Add("--client"); start.ArgumentList.Add(selectedClient);
            start.ArgumentList.Add("--output"); start.ArgumentList.Add(output);
            start.ArgumentList.Add("--server-root"); start.ArgumentList.Add(LauncherClientContext.ServerRoot(root));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动共享 PVF 解析器。");
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); } catch { }
                try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { }
                throw;
            }
            var error = await stderr;
            _ = await stdout;
            if (process.ExitCode != 0) throw new InvalidDataException(string.IsNullOrWhiteSpace(error) ? "客户端资源解析失败。" : error.Trim());
            if (!File.Exists(output)) throw new InvalidDataException("资源解析器没有生成索引文件。");
            if (new FileInfo(output).Length > 256L * 1024 * 1024) throw new InvalidDataException("资源索引超过容量，请检查 PVF。");
            var catalogText = await File.ReadAllTextAsync(output, timeout.Token);
            using var doc = await Task.Run(() => JsonDocument.Parse(catalogText), timeout.Token);
            var json = doc.RootElement;
            var pvf = json.GetProperty("pvf"); var packs = json.GetProperty("imagePacks2"); var database = json.GetProperty("database");
            var catalog = await Task.Run(() => new GmCatalogIndex(json.TryGetProperty("items", out var catalogItems) && catalogItems.ValueKind == JsonValueKind.Array
                ? catalogItems.EnumerateArray().Select(row => new GmCatalogItem(
                    row.TryGetProperty("id", out var id) && id.TryGetUInt32(out var itemId) ? itemId : 0,
                    Read(row, "kind"), Read(row, "group"), Read(row, "path"), Read(row, "name"))).Where(row => row.Id != 0).ToArray()
                : [], timeout.Token), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (!Current()) return;
            string directoryStatus = Read(database, "status");
            gmCatalog = catalog;
            gmScan = new GmClientScanState
            {
                Ready = json.TryGetProperty("ready", out var ready) && ready.GetBoolean(),
                Status = (pvf.TryGetProperty("cacheHit", out var cached) && cached.GetBoolean() ? "已加载 PVF 名称索引" : "PVF 名称索引已构建并保存")
                    + (GetInt(pvf, "unnamedCount") > 0 ? $"（{GetInt(pvf, "unnamedCount")} 项无名称，可按 ID 搜索）" : ""),
                CatalogPath = output,
                EquipmentCount = GetInt(pvf, "equipmentCount"),
                StackableCount = GetInt(pvf, "stackableCount"),
                ImagePackCount = GetInt(packs, "fileCount"),
                DatabaseStatus = string.IsNullOrEmpty(directoryStatus) ? "unavailable" : directoryStatus,
                DatabaseId = database.TryGetProperty("databaseId", out var logicalId) && logicalId.ValueKind == JsonValueKind.String
                    && logicalId.TryGetGuid(out var databaseId) ? databaseId : null,
                PvfSha256 = Read(pvf, "sha256"),
                Characters = directoryStatus == "ready" && database.TryGetProperty("characters", out var characterRows) && characterRows.ValueKind == JsonValueKind.Array
                    ? characterRows.EnumerateArray().Select(row => new GmCharacterState(GetInt(row, "id"), Read(row, "name"))).ToList()
                    : []
            };
            if (!busy) Toast($"GM 索引已就绪：装备 {gmScan.EquipmentCount}，道具 {gmScan.StackableCount}");
        }
        catch (OperationCanceledException)
        {
            if (Current()) gmScan = new GmClientScanState { Status = cancellation.IsCancellationRequested ? "资源解析已取消" : "后台资源解析超时，可重新解析。" };
        }
        catch (Exception error)
        {
            if (Current())
            {
                string detail = error.Message;
                try
                {
                    string log = LauncherDiagnostics.CreateLog(root, "后台 GM 索引加载失败"); LauncherDiagnostics.Append(log, error.ToString());
                    detail += "；日志：" + log; if (!busy) lastOperationLog = log;
                }
                catch (Exception logError) { detail += "；无法写入日志：" + logError.Message; }
                gmScan = new GmClientScanState { Status = "资源解析失败：" + detail };
                if (!busy) Toast("GM 索引加载失败，详情见 GM 工具；不影响启动操作。");
            }
        }
        finally
        {
            if (Current()) { resourceScanCancellation = null; SendState(); SendPanelState(); }
            cancellation.Dispose();
        }
    }

    private void ShowOperationFailure(string message, string? logPath, Exception? error = null)
    {
        try
        {
            logPath ??= LauncherDiagnostics.CreateLog(root, message);
            LauncherDiagnostics.Append(logPath, error?.ToString() ?? message); lastOperationLog = logPath;
        }
        catch (Exception logError)
        {
            MessageBox.Show(this, message + "\n\n" + error + "\n\n无法保存详细日志：" + logError.Message,
                "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        string runtime = Path.Combine(LauncherClientContext.ServerRoot(root), "runtime");
        if (MessageBox.Show(this, message + "\n\n本次详细日志：\n" + logPath + "\n\n服务端及客户端兼容日志：\n" + runtime
            + "\n\n是否打开本次日志所在目录？可将日志文件发给开发者。", "操作失败", MessageBoxButtons.YesNo, MessageBoxIcon.Error, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            OpenFolder(Path.GetDirectoryName(logPath)!);
    }
}
