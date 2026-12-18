using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF100.CloudLauncher;

internal static class CloudDirectToolsVerification
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "direct-tools-" + Guid.NewGuid().ToString("N"));
        string[] legacy = ["Launcher/DNF100Launcher.exe", "ResourceCompatibility/DNF100ResourceLauncher.exe",
            "ResourceCompatibility/DNF100ResourceLauncher.dll", "ResourceCompatibility/DNF100ResourceLauncher.deps.json",
            "ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"];
        const string direct = "Launcher/DNF100DirectTransport.dll";
        byte[] content = Encoding.ASCII.GetBytes("synthetic tool bytes; never executable");
        string hash = Convert.ToHexString(SHA256.HashData(content));
        try
        {
            foreach (string path in legacy.Append(direct))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
                await File.WriteAllBytesAsync(Path.Combine(root, path), content);
            }
            async Task Manifest(IEnumerable<string> paths) => await File.WriteAllTextAsync(Path.Combine(root, "cloud-tools.json"),
                JsonSerializer.Serialize(new {schema = 1, files = paths.Select(path => new {path, sha256 = hash})}));
            var verify = typeof(NativeCloudLaunch).GetMethod("VerifyToolsAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            async Task<bool> Rejected()
            {
                try { await (Task)verify.Invoke(null, [root])!; return false; }
                catch (InvalidDataException) { return true; }
            }
            await Manifest(legacy);
            check(await Rejected(), "startup rejects an existing direct DLL omitted from authenticated tools manifest");
            await Manifest(legacy.Append(direct));
            check(!await Rejected(), "startup accepts a complete hash-verified direct tools pair");
            await File.WriteAllBytesAsync(Path.Combine(root, direct), Enumerable.Repeat((byte)'X', content.Length).ToArray());
            check(await Rejected(), "startup rejects same-size altered direct transport DLL");
        }
        finally
        {
            string resolved = Path.GetFullPath(root);
            if (!resolved.StartsWith(Path.GetFullPath(AppContext.BaseDirectory) + "direct-tools-", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Synthetic tools cleanup escaped its owned output.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }
}
