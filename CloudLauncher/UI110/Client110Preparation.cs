using System.IO;
using System.Text.Json;

namespace DNF110.CloudLauncher;

/// <summary>
/// 110CN 客户端目录检测与 ACE 组件移出/还原工具：
///   - 仅检测客户端目录是否存在 DNF.exe 与 Script.pvf，绝不校验、备份或替换 DNF.exe；
///   - 检测并可选移出 ACE 反作弊组件（AntiCheatExpert、ACE-Helper.exe、TCLS/ACE-Helper.exe）；
///   - 移出的 ACE 组件无损备份至 &lt;客户端目录&gt;/.dnf110-backup/ace/，支持随时一键还原。
/// </summary>
public static class Client110Preparation
{
    public const string BackupFolderName = ".dnf110-backup";
    public static readonly string[] AceRelativePaths =
    [
        "AntiCheatExpert",
        "ACE-Helper.exe",
        @"TCLS\ACE-Helper.exe"
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public sealed record ClientStatus(
        bool DirectoryExists,
        bool HasDnfExe,
        bool HasScriptPvf,
        string[] PresentAceComponents,
        bool HasAceBackup)
    {
        public bool IsReady => DirectoryExists && HasDnfExe && HasScriptPvf && PresentAceComponents.Length == 0;

        public string Summary
        {
            get
            {
                if (!DirectoryExists) return "未选择有效的 110CN 客户端目录";
                if (!HasDnfExe) return "目录中缺少 DNF.exe";
                if (!HasScriptPvf) return "目录中缺少 Script.pvf";
                if (PresentAceComponents.Length > 0) return $"检测到 {PresentAceComponents.Length} 项 ACE 组件残留，请先一键移出";
                return "客户端已就绪，可直接登录游戏";
            }
        }
    }

    private sealed record BackupManifest(int Schema, DateTimeOffset CreatedUtc, string[] MovedAceComponents);

    public static ClientStatus Inspect(string? clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            return new ClientStatus(false, false, false, [], false);

        string root = Path.GetFullPath(clientDirectory);
        bool hasDnf = File.Exists(Path.Combine(root, "DNF.exe"));
        bool hasPvf = File.Exists(Path.Combine(root, "Script.pvf"));
        var presentAce = AceRelativePaths
            .Where(rel => PathExists(Path.Combine(root, rel)))
            .ToArray();
        bool hasAceBackup = File.Exists(Path.Combine(root, BackupFolderName, "backup-manifest.json"));

        return new ClientStatus(true, hasDnf, hasPvf, presentAce, hasAceBackup);
    }

    public static string RemoveAce(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            throw new DirectoryNotFoundException("请先选择有效的 110CN 客户端目录。");
        if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
            throw new IOException("请先关闭正在运行的 DNF.exe 再移出 ACE 组件。");

        string root = Path.GetFullPath(clientDirectory);
        string backupRoot = Path.Combine(root, BackupFolderName);
        string manifestPath = Path.Combine(backupRoot, "backup-manifest.json");
        Directory.CreateDirectory(backupRoot);

        var existing = File.Exists(manifestPath)
            ? JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath), Json)
            : null;
        var movedAce = new HashSet<string>(existing?.MovedAceComponents ?? [], StringComparer.OrdinalIgnoreCase);

        var actions = new List<string>();
        foreach (string rel in AceRelativePaths)
        {
            string src = Path.Combine(root, rel);
            if (!PathExists(src)) continue;
            string dst = Path.Combine(backupRoot, "ace", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (PathExists(dst))
                DeletePath(dst);
            MovePath(src, dst);
            movedAce.Add(rel);
            actions.Add(rel);
        }

        if (movedAce.Count > 0)
        {
            var manifest = new BackupManifest(2, DateTimeOffset.UtcNow, movedAce.ToArray());
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, Json));
        }

        return actions.Count == 0
            ? "未发现 ACE 残留组件，客户端已就绪"
            : "已移出 ACE 组件（" + string.Join("、", actions) + "），原文件已备份至 .dnf110-backup";
    }

    public static string RestoreAce(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            throw new DirectoryNotFoundException("请先选择有效的 110CN 客户端目录。");
        if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
            throw new IOException("请先关闭正在运行的 DNF.exe 再还原 ACE 备份。");

        string root = Path.GetFullPath(clientDirectory);
        string backupRoot = Path.Combine(root, BackupFolderName);
        string manifestPath = Path.Combine(backupRoot, "backup-manifest.json");
        if (!File.Exists(manifestPath))
            return "未找到 ACE 备份记录，无需还原";

        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath), Json)
            ?? throw new InvalidDataException("备份清单损坏。");

        var restored = new List<string>();
        foreach (string rel in manifest.MovedAceComponents)
        {
            string backupItem = Path.Combine(backupRoot, "ace", rel);
            string target = Path.Combine(root, rel);
            if (!PathExists(backupItem)) continue;
            if (PathExists(target)) DeletePath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            MovePath(backupItem, target);
            restored.Add(rel);
        }

        File.Delete(manifestPath);
        try { Directory.Delete(backupRoot, recursive: true); } catch (IOException) { }

        return restored.Count == 0
            ? "未发现需要还原的 ACE 备份文件"
            : "已无损还原 ACE 组件：" + string.Join("、", restored);
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void MovePath(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }

    private static void DeletePath(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else if (File.Exists(path)) File.Delete(path);
    }
}
