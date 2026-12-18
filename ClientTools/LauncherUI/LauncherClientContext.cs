using System.Text.Json;

namespace S9A1.LauncherUI;

internal static class LauncherClientContext
{
    internal static string ServerRoot(string root) =>
        File.Exists(Path.Combine(root, "Tool", "Local-Run.ps1")) ? Path.Combine(root, "Server") : root;

    internal static string Resolve(string root, string? explicitClient, string savedClient)
    {
        if (!string.IsNullOrWhiteSpace(explicitClient)) return explicitClient;
        string configured = "";
        var releaseSelection = Path.Combine(ServerRoot(root), "config", "client.local.json");
        if (File.Exists(releaseSelection))
        {
            using var selection = JsonDocument.Parse(File.ReadAllText(releaseSelection));
            if (selection.RootElement.TryGetProperty("ClientDirectory", out var selected)) configured = selected.GetString() ?? "";
        }
        foreach (var name in new[] { "server.json", "local.json" })
        {
            var file = Path.Combine(ServerRoot(root), "config", name);
            if (!File.Exists(file)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("Gameplay", out var gameplay) &&
                gameplay.TryGetProperty("ClientDirectory", out var path))
                configured = path.GetString() ?? "";
        }
        var environment = Environment.GetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory");
        if (!string.IsNullOrWhiteSpace(environment)) configured = environment;
        return string.IsNullOrWhiteSpace(configured) ? savedClient : configured;
    }
    internal static string? ValidationError(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return "尚未选择有效客户端目录。";
        var missing = new List<string>();
        foreach (string file in new[] {"DNF.exe", "DNFBase.dll", "TenProxy.dll", "Script.pvf", "sk.dat", "dstr.dat", "D3DX9_43.dll", "fmodex64.dll"})
            if (!File.Exists(Path.Combine(directory, file)) || new FileInfo(Path.Combine(directory, file)).Length == 0) missing.Add(file);
        foreach (string folder in new[] {"ImagePacks2", "Music", "SoundPacks"})
            if (!Directory.Exists(Path.Combine(directory, folder))) missing.Add(folder + "（目录）");
        return missing.Count == 0 ? null : "此目录不是完整的匹配客户端，缺少或为空：\n" + string.Join("、", missing)
            + "\n请选择直接包含 DNF.exe 的客户端根目录，不要选择服务端发布包、游戏父目录或 ImagePacks2 子目录。";
    }

}
