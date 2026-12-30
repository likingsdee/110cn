using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF100.Updates;

internal static class Program
{
    private const string Launcher = "DNF110CloudLauncher.exe";
    private static readonly string[] ServerFiles = ["Script.pvf", "sk.dat"];
    private static readonly string[] Resources =
    [
        .. ServerFiles, "DNF.exe", "dstr.dat", "audio.xml",
        "ImagePacks2/sprite_character_mage_effect_exticion.NPK",
        "ImagePacks2/sprite_character_mage_effect_dragonspearadvent.NPK",
        "SoundPacks/sounds_char_wizard.npk", "SoundPacks/sounds_char_wizard_effect.npk"
    ];
    private static readonly string[] Images =
    [
        "ClientAssets/aside-bg.png", "ClientAssets/btn-lg.png", "ClientAssets/btn-login.png",
        "ClientAssets/dnf-logo.png", "ClientAssets/gamerole.png", "ClientAssets/winbg.png",
        "ClientAssets/window-controls.png"
    ];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private sealed record ClientExe(long Size, string Sha256, UpdateDelta Delta);
    private sealed record Inputs(string Sha256, Dictionary<string, string> Files, ClientExe Dnf);

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Hash(stream);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void Match(string actual, string expected, string name) =>
        Check(actual.Equals(expected, StringComparison.OrdinalIgnoreCase), $"校验失败 {name}，实际 SHA-256 为 {actual}");

    private static string FileAt(string root, string relative)
    {
        string path = Path.Combine(root, relative);
        Check(File.Exists(path) && new FileInfo(path).Length > 0, $"缺少文件或文件为空 {path}");
        return path;
    }

    // Only select the fixed inputs. Never enumerate a game install or unpack paths from the archive.
    private static async Task Prepare(string specPath, string source, string dest, string mode, string? executable)
    {
        Check(mode is "Server" or "Client" or "All" or "Prepare", "无效目标");
        bool server = mode == "Server";
        string[] wanted = server ? ServerFiles : [.. Resources, .. Images];
        Check(!Directory.Exists(dest) && !File.Exists(dest), "素材输出目录已存在");
        Directory.CreateDirectory(dest);
        bool local = Directory.Exists(source);
        var spec = JsonSerializer.Deserialize<Inputs>(File.ReadAllBytes(specPath), Json)!;
        using var file = local ? null : File.OpenRead(source);
        if (file != null)
        {
            Match(Hash(file), spec.Sha256, "Release 素材包");
            file.Position = 0;
        }
        using var archive = file == null ? null : new ZipArchive(file, ZipArchiveMode.Read);

        void CopyInput(string name)
        {
            string path = Path.Combine(dest, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (archive == null)
            {
                File.Copy(FileAt(source, name), path);
                return;
            }
            var entry = archive.GetEntry(name) ?? throw new InvalidDataException("缺少素材 " + name);
            entry.ExtractToFile(path, overwrite: false);
            Match(Hash(path), spec.Files[name], name);
        }

        if (!server)
        {
            string input = executable ?? Path.Combine(source, "DNF.exe");
            Check(File.Exists(input), "请用 -DnfPath 指向自己的配套 DNF.exe，详见 REFERENCE-110CN.md。");
            string target = Path.Combine(dest, "DNF.exe");
            if (local)
            {
                Check(new FileInfo(input).Length > 0, "本地 DNF.exe 为空");
                File.Copy(input, target);
            }
            else
            {
                string digest = Hash(input);
                var exe = spec.Dnf;
                if (digest.Equals(exe.Sha256, StringComparison.OrdinalIgnoreCase))
                    File.Copy(input, target);
                else
                {
                    Match(digest, exe.Delta.BaseSha256, "DNF.exe 基线不匹配，请使用文档列出的基线或目标版本");
                    CopyInput("DNF.exe.patch");
                    var info = new UpdateFile("DNF.exe", exe.Size, exe.Sha256, [exe.Delta]);
                    await DeltaPatch.ApplyAsync(input, Path.Combine(dest, "DNF.exe.patch"), target, info,
                        exe.Delta, CancellationToken.None);
                    File.Delete(Path.Combine(dest, "DNF.exe.patch"));
                }
                Match(Hash(target), exe.Sha256, "生成的 DNF.exe");
            }
        }
        foreach (string item in wanted.Where(n => n != "DNF.exe")) CopyInput(item);
        Console.WriteLine($"已准备 {wanted.Length} 项输入，PVF SHA-256 为 {Hash(Path.Combine(dest, "Script.pvf"))}");
    }

    private static void Pack(string source, string output, string version, bool withServer, string readme)
    {
        string cloud = Path.Combine(output, "CloudServer110");
        string updates = Path.Combine(withServer ? cloud : output, "client-updates");
        Check(!Directory.Exists(updates), "更新目录已存在，拒绝覆盖");
        UpdateFile[] entries = Resources.Select(n =>
        {
            string path = FileAt(source, n);
            return new UpdateFile(n, new FileInfo(path).Length, Hash(path));
        }).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var manifest = new UpdateManifest(1, UpdateRules.Profile110, version, entries);
        UpdateRules.Validate(manifest, UpdateRules.Profile110);
        if (withServer)
            foreach (string n in ServerFiles)
                Match(Hash(FileAt(cloud, "game/Data/Pvf/" + n)), entries.Single(e => e.Path == n).Sha256, n);

        string blobs = Path.Combine(updates, "files");
        Directory.CreateDirectory(blobs);
        string zip = Path.Combine(output, "110CN-Client-" + version + ".zip");
        var members = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            void Add(string path, string name, string digest)
            {
                var level = name.EndsWith(".pvf", StringComparison.OrdinalIgnoreCase)
                    ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
                archive.CreateEntryFromFile(path, name, level);
                members.Add(name, digest);
            }
            foreach (var entry in entries)
            {
                string blob = Path.Combine(blobs, entry.Sha256);
                if (!File.Exists(blob)) File.Copy(FileAt(source, entry.Path), blob);
                Match(Hash(blob), entry.Sha256, entry.Path);
                Add(blob, entry.Path, entry.Sha256);
            }
            string launcher = FileAt(output, "Launcher110/" + Launcher);
            Add(launcher, Launcher, Hash(launcher));
            Add(readme, "110CN-Readme.txt", Hash(readme));
        }
        using (var archive = ZipFile.OpenRead(zip))
        {
            Check(archive.Entries.Count == members.Count, "补丁文件数不匹配");
            foreach (var item in archive.Entries)
            {
                using var stream = item.Open();
                Match(Hash(stream), members[item.FullName], item.FullName);
                members.Remove(item.FullName);
            }
            Check(members.Count == 0, "补丁缺少文件");
        }
        File.WriteAllBytes(Path.Combine(updates, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
        File.WriteAllText(Path.Combine(output, "SHA256SUMS.txt"),
            Hash(zip).ToLowerInvariant() + "  " + Path.GetFileName(zip) + "\n", new UTF8Encoding(false));
        Console.WriteLine($"玩家补丁和 {entries.Length} 项网关更新已校验");
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["prepare", var spec, var src, var dest, var mode, .. var extra] when extra.Length <= 1:
                    await Prepare(spec, src, dest, mode, extra.SingleOrDefault());
                    break;
                case ["pack", var source, var output, var version, var kind, var readme] when kind is "All" or "Client":
                    Pack(source, output, version, kind == "All", readme);
                    break;
                default:
                    throw new ArgumentException("请从仓库根目录使用 Build-110CN.ps1");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
