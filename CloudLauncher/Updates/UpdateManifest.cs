using System.IO;
using System.Text.RegularExpressions;

namespace DNF100.Updates;

public sealed record UpdateDelta(string Algorithm, long BaseSize, string BaseSha256, long Size, string Sha256);
public sealed record UpdateFile(string Path, long Size, string Sha256, UpdateDelta[]? Deltas = null);
public sealed record UpdateManifest(int Schema, string Profile, string Version, UpdateFile[] Files, string? DownloadBaseUrl = null);

public static class UpdateRules
{
    public const string Profile = "s9a1-100cn-v1";
    public const string Profile110 = "s9a1-110cn-v1";
    public const int MaximumManifestBytes = 1024 * 1024;
    public static void Validate(UpdateManifest manifest, string expectedProfile = Profile)
    {
        if (manifest.Schema != 1 || manifest.Profile != expectedProfile || manifest.Version is null ||
            !Regex.IsMatch(manifest.Version, "^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$") ||
            manifest.Files is null || manifest.Files.Length is < 1 or > 4096)
            throw new InvalidDataException("客户端更新清单版本或格式不匹配。");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blobs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null) throw new InvalidDataException("更新清单含空条目。");
            ValidatePath(file.Path, expectedProfile);
            if (!paths.Add(file.Path) || file.Size is <= 0 or > 4L * 1024 * 1024 * 1024 ||
                file.Sha256 is null || !Regex.IsMatch(file.Sha256, "^[A-Fa-f0-9]{64}$"))
                throw new InvalidDataException("更新清单含重复路径或无效大小、摘要。");
            if (blobs.TryGetValue(file.Sha256, out long size) && size != file.Size)
                throw new InvalidDataException("相同摘要的文件大小不一致。");
            blobs[file.Sha256] = file.Size;
            if (file.Deltas is not null)
            {
                if (!file.Path.Equals("Script.pvf", StringComparison.OrdinalIgnoreCase) || file.Deltas.Length is < 1 or > 8)
                    throw new InvalidDataException("差分更新仅支持 PVF，最多保留八个基线。");
                var bases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var delta in file.Deltas)
                {
                    if (delta is null || delta.Algorithm != "dnf-copy-v1" || delta.BaseSize is <= 0 or > 4L * 1024 * 1024 * 1024 ||
                        delta.BaseSha256 is null || !Regex.IsMatch(delta.BaseSha256, "^[A-Fa-f0-9]{64}$") || !bases.Add(delta.BaseSha256) ||
                        delta.BaseSha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase) || delta.Size is < 89 || delta.Size >= file.Size ||
                        delta.Sha256 is null || !Regex.IsMatch(delta.Sha256, "^[A-Fa-f0-9]{64}$"))
                        throw new InvalidDataException("PVF 差分更新大小、摘要或算法不合法。");
                    if (blobs.TryGetValue(delta.Sha256, out long patchSize) && patchSize != delta.Size)
                        throw new InvalidDataException("差分摘要对应的大小不一致。");
                    blobs[delta.Sha256] = delta.Size;
                }
            }
            total += file.Size;
            if (total > 16L * 1024 * 1024 * 1024) throw new InvalidDataException("本次客户端更新过大。");
            if (expectedProfile == Profile)
            {
                string? pin = file.Path.ToLowerInvariant() switch
                {
                    "dnfbase.dll" => "5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA",
                    "tenproxy.dll" => "8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3",
                    _ => null
                };
                if (pin is not null && !pin.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新文件不符合当前原生客户端版本：" + file.Path);
            }
        }
        foreach (string path in paths)
        {
            int slash = path.IndexOf('/');
            while (slash >= 0)
            {
                if (paths.Contains(path[..slash])) throw new InvalidDataException("更新文件和目录发生冲突。");
                slash = path.IndexOf('/', slash + 1);
            }
        }
        if (paths.Any(p => p.StartsWith("ClientTools/", StringComparison.OrdinalIgnoreCase)) &&
            !paths.Contains("ClientTools/cloud-tools.json"))
            throw new InvalidDataException("配套组件必须同时发布 cloud-tools.json。");
    }

    public static IEnumerable<UpdateFile> Blobs(UpdateManifest manifest) => manifest.Files.Concat(
        manifest.Files.SelectMany(file => file.Deltas ?? []).Select(delta => new UpdateFile("Script.pvf", delta.Size, delta.Sha256)));

    public static bool SameFile(UpdateFile left, UpdateFile right) => left.Path == right.Path && left.Size == right.Size &&
        left.Sha256 == right.Sha256 && (left.Deltas ?? []).SequenceEqual(right.Deltas ?? []);

    public static void ValidatePath(string path, string expectedProfile = Profile)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 180 || path.Contains('\\') ||
            path.Split('/').Any(p => !Regex.IsMatch(p, "^[A-Za-z0-9_-][A-Za-z0-9_.-]*$") ||
                p.EndsWith('.') || Regex.IsMatch(p, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])($|\\.)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("更新路径不合法：" + path);
        string lower = path.ToLowerInvariant();
        string extension = System.IO.Path.GetExtension(lower);
        bool allowed = lower is "script.pvf" or "sk.dat" or "dstr.dat" or "clienttools/cloud-tools.json" ||
            (expectedProfile == Profile110 && lower is "dnf.exe" or "audio.xml" or
                "soundpacks/sounds_char_wizard.npk" or "soundpacks/sounds_char_wizard_effect.npk") ||
            (!lower.Contains('/') && extension == ".dll") ||
            (lower.StartsWith("imagepacks2/") && extension == ".npk") ||
            ((lower.StartsWith("clienttools/launcher/") || lower.StartsWith("clienttools/resourcecompatibility/")) &&
             extension is ".dll" or ".exe" or ".json" or ".dat" or ".bin");
        if (!allowed) throw new InvalidDataException("此路径不属于可更新的客户端资源：" + path);
    }

    public static string ResolvePath(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\\') ||
            relative.Split('/').Any(p => p.Length == 0 || p is "." or ".."))
            throw new InvalidDataException("更新路径必须位于目标目录内。");
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string path = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新路径超出目标目录。");
        return path;
    }

    public static void RejectLinks(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root);
        string fullPath = Path.GetFullPath(path);
        if (!fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) &&
            !fullPath.StartsWith(fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新路径超出目标目录。");
        // Check ancestors above root too: selecting a junction must not bypass the boundary.
        for (string? current = fullPath; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("更新路径中包含链接，请使用实际客户端目录：" + current);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
