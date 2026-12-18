using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace S9A1.LauncherUI;

internal sealed record LocalSaveTarget(Guid ServerUuid, int Port, string Database, string CredentialsFile);
internal sealed record LocalSaveProfile(string Format, string MySqlBin, string BackupCredentialsFile, LocalSaveTarget? Rehearsal);
internal sealed record LocalSaveConfiguration(string Problem, string ProfileSha256, LocalSaveTarget? Target);
internal sealed record LocalSaveBackup(string Id, string Name, string Time, string Size, string ManifestSha256);

// This is a launcher projection. MySQL scripts remain the authority for the
// actual endpoint, maintenance lock, credentials, dump and restored byte checks.
internal static class LocalSaveManagement
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Regex BackupName = new(@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z");
    internal static string ProfilePath(string root) => Path.Combine(root, "Server", "config", "save-management.local.json");
    internal static string BackupRoot(string root) => Path.Combine(root, "Work", "SaveBackups");

    internal static LocalSaveConfiguration Load(string root)
    {
        if (!File.Exists(Path.Combine(root, "Tool", "Manage-LocalSaves.ps1")))
            return new("此版本缺少本机 MySQL 备份入口，请使用包含配套工具的源码版。", "", null);
        if (!File.Exists(ProfilePath(root)))
            return new("尚未配置本机备份工具与维护凭据。点击“选择维护配置”。", "", null);
        try
        {
            byte[] bytes = ReadRegularFile(ProfilePath(root), 65536);
            var profile = JsonSerializer.Deserialize<LocalSaveProfile>(bytes, JsonOptions)
                ?? throw new InvalidDataException("维护配置为空。");
            Validate(profile);
            return new("", Convert.ToHexString(SHA256.HashData(bytes)), profile.Rehearsal);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException)
        { return new("本机备份配置无效：" + e.Message, "", null); }
    }

    internal static void ImportProfile(string root, string path)
    {
        byte[] bytes = ReadRegularFile(path, 65536);
        Validate(JsonSerializer.Deserialize<LocalSaveProfile>(bytes, JsonOptions)
            ?? throw new InvalidDataException("维护配置为空。"));
        string destination = ProfilePath(root);
        EnsureRegularPath(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination)) EnsureRegularPath(destination);
        string pending = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(pending, bytes); File.Move(pending, destination, overwrite: true); }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static void Validate(LocalSaveProfile profile)
    {
        if (profile.Format != "S9A1-LocalSaveManagement/v1") throw new InvalidDataException("维护配置版本不匹配。");
        foreach (string file in new[] { Path.Combine(profile.MySqlBin ?? "", "mysql.exe"),
            Path.Combine(profile.MySqlBin ?? "", "mysqldump.exe"), profile.BackupCredentialsFile })
        {
            if (!Path.IsPathFullyQualified(file) || !File.Exists(file)) throw new InvalidDataException("数据库工具或维护凭据文件不存在。");
            EnsureRegularPath(file);
        }
        if (profile.Rehearsal is { } target)
        {
            if (target.ServerUuid == Guid.Empty || target.Port is < 1 or > 65535
                || !Regex.IsMatch(target.Database ?? "", @"\As9a1_test_[a-f0-9]{32}\z")
                || !Path.IsPathFullyQualified(target.CredentialsFile) || !File.Exists(target.CredentialsFile))
                throw new InvalidDataException("演练只允许明确指定的本机隔离空库及其独立凭据。");
            EnsureRegularPath(target.CredentialsFile);
        }
    }

    internal static string BackupPath(string root, string id)
    {
        if (!BackupName.IsMatch(id)) throw new InvalidDataException("备份标识无效。");
        string path = Path.Combine(BackupRoot(root), id);
        EnsureRegularPath(path);
        return path;
    }

    internal static LocalSaveBackup[] ReadBackups(string root)
    {
        string directory = BackupRoot(root);
        if (!Directory.Exists(directory)) return [];
        EnsureRegularPath(directory);
        var result = new List<LocalSaveBackup>();
        // Retain at most 1000 directory names and expose at most 200 complete
        // snapshots. Payload SHA256 is checked by the restoration script.
        var candidates = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateDirectories(directory))
            if (BackupName.IsMatch(Path.GetFileName(path)))
            {
                candidates.Add(path);
                if (candidates.Count > 1000) candidates.Remove(candidates.Min!);
            }
        foreach (string path in candidates.Reverse())
        {
            string id = Path.GetFileName(path);
            if (!BackupName.IsMatch(id)) continue;
            try
            {
                EnsureRegularPath(path);
                byte[] bytes = ReadRegularFile(Path.Combine(path, "manifest.json"), 65536);
                using var manifest = JsonDocument.Parse(bytes);
                var m = manifest.RootElement;
                if (m.GetProperty("Format").GetString() != "S9A1-MySqlBackup/v1"
                    || m.GetProperty("RecoveryMode").GetString() != "FullSnapshot"
                    || m.GetProperty("ComparisonProfile").GetString() != "mysqldump-primary-key/v2"
                    || m.GetProperty("Payload").GetString() != "backup.sql"
                    || !Regex.IsMatch(m.GetProperty("Sha256").GetString() ?? "", @"\A[0-9a-fA-F]{64}\z")
                    || !Regex.IsMatch(m.GetProperty("Database").GetString() ?? "", @"\A[A-Za-z0-9_]{1,64}\z")
                    || m.GetProperty("DatabaseId").GetGuid() == Guid.Empty || m.GetProperty("ServerUuid").GetGuid() == Guid.Empty
                    || m.GetProperty("Port").GetInt32() is < 1 or > 65535
                    || m.GetProperty("StorageFormatVersion").GetInt32() is < 1 or > 6
                    || m.GetProperty("Phase").GetString() is not ("Validated" or "Active")
                    || m.GetProperty("WriterGeneration").GetInt64() < 0
                    || m.GetProperty("Phase").GetString() == "Validated" && m.GetProperty("WriterGeneration").GetInt64() != 0
                    || m.GetProperty("Modules").GetString() != "foundation,local-entry") continue;
                string payload = Path.Combine(path, "backup.sql"); EnsureRegularPath(payload);
                long length = new FileInfo(payload).Length;
                if (length <= 0 || length != m.GetProperty("Bytes").GetInt64()) continue;
                var finished = m.GetProperty("FinishedUtc").GetDateTimeOffset();
                result.Add(new(id, m.GetProperty("Database").GetString() + " · " + id,
                    finished.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), $"{length / 1048576d:F2} MiB",
                    Convert.ToHexString(SHA256.HashData(bytes))));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException
                or KeyNotFoundException or InvalidOperationException or FormatException) { /* Not a complete usable manifest. */ }
            if (result.Count == 200) break;
        }
        return result.ToArray();
    }

    internal static ProcessStartInfo Command(string root, string mode, string reviewedProfileSha256, LocalSaveBackup? backup = null)
    {
        if (mode is not ("Backup" or "Rehearse") || !Regex.IsMatch(reviewedProfileSha256, @"\A[0-9a-fA-F]{64}\z")
            || mode == "Rehearse" && backup is null) throw new InvalidDataException("备份操作参数无效。");
        var command = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe"))
        { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "Tool", "Manage-LocalSaves.ps1"),
            "-Root", root, "-Mode", mode, "-ReviewedProfileSha256", reviewedProfileSha256 }) command.ArgumentList.Add(arg);
        if (backup is not null)
        {
            BackupPath(root, backup.Id);
            command.ArgumentList.Add("-BackupId"); command.ArgumentList.Add(backup.Id);
            command.ArgumentList.Add("-ReviewedManifestSha256"); command.ArgumentList.Add(backup.ManifestSha256);
        }
        return command;
    }

    private static byte[] ReadRegularFile(string path, long limit)
    {
        EnsureRegularPath(path);
        using var input = File.OpenRead(path);
        if (input.Length <= 0 || input.Length > limit) throw new InvalidDataException("维护文件大小无效。");
        byte[] bytes = new byte[(int)input.Length]; input.ReadExactly(bytes); return bytes;
    }
    private static void EnsureRegularPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("维护文件不能使用链接或重解析路径。");
    }
}
