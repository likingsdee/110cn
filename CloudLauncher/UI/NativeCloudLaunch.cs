using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DNF100.CloudLauncher;

internal sealed class NativeCloudLaunch
{
    private static readonly (string Name, string Hash)[] ClientPins =
    [
        ("DNF.exe", "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B"),
        ("DNFBase.dll", "5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA"),
        ("TenProxy.dll", "8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3")
    ];

    internal static bool IsMatchingClientDirectory(string directory)
    {
        string path=Path.Combine(directory,ClientPins[0].Name);
        if(!File.Exists(path))return false;
        try
        {
            using var stream=File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream))==ClientPins[0].Hash;
        }
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }

    internal static async Task<Process> StartAsync(string clientDirectory, CloudAttestation attestation,
        bool nativeTownProfile140, IProgress<string> progress)
    {
        string client = Path.GetFullPath(clientDirectory);
        await VerifyClientAsync(client, progress);
        string tools = Path.Combine(client, "ClientTools");
        if (!File.Exists(Path.Combine(tools, "cloud-tools.json")))
            tools = Path.Combine(AppContext.BaseDirectory, "ClientTools");
        await VerifyToolsAsync(tools);
        string launcher = Path.Combine(tools, "Launcher", "DNF100Launcher.exe");
        string resourceLauncher = Path.Combine(tools, "ResourceCompatibility", "DNF100ResourceLauncher.exe");
        string project = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HF100CloudLauncher", "sessions", Guid.NewGuid().ToString("N"));
        string configuration = Path.Combine(project, "runtime", "config", "instance.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configuration)!);
        await File.WriteAllTextAsync(configuration, CreateConfiguration(client, attestation.DirectLaunch, nativeTownProfile140));
        var arguments = new[]
        {
            "--client-dir", client, "--delegate-launcher", launcher, "--project", project,
            "--cloud-verified", attestation.PipeName, "--cloud-nonce", attestation.Nonce
        };
        var start = CreateResourceStartInfo(resourceLauncher, client, arguments);
        progress.Report("正在启动匹配客户端并安装资源兼容组件…");
        using var resource = Process.Start(start) ?? throw new InvalidOperationException("无法启动客户端兼容组件。");
        using var deadline = new CancellationTokenSource(ClientStartupTimeouts.ResourceProcessWaitMs);
        try { await resource.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            // The bounded native tool owns its descendants and failure cleanup.
            throw new InvalidOperationException("等待客户端启动超时，请查看本次会话的兼容日志。" + project);
        }
        if (resource.ExitCode != 0)
            throw new InvalidOperationException("客户端兼容启动失败，请查看本次会话日志。" + project);

        string receipt = Path.Combine(project, "runtime", "logs", "launcher-startup-ready.json");
        if (!File.Exists(receipt) || new FileInfo(receipt).Length > 4096)
            throw new InvalidDataException("客户端兼容组件没有返回本次启动的进程身份。");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(receipt));
        var proof = document.RootElement;
        if (proof.GetProperty("Schema").GetInt32() != 1)
            throw new InvalidDataException("客户端启动身份格式不匹配。");
        int pid = proof.GetProperty("ClientPid").GetInt32();
        long created = proof.GetProperty("ClientCreated").GetInt64();
        string expectedImage = Path.Combine(client, "DNF.exe");
        if (!string.Equals(proof.GetProperty("ClientImage").GetString(), expectedImage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("客户端启动身份与所选目录不一致。");
        var game = Process.GetProcessById(pid);
        try
        {
            if (game.HasExited || game.StartTime.ToUniversalTime().ToFileTimeUtc() != created
                || !string.Equals(ReadImagePath(pid), expectedImage, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("客户端进程已退出或本次启动身份失效。");
            return game;
        }
        catch { game.Dispose(); throw; }
    }

    internal static string CreateConfiguration(string client, CloudDirectLaunch direct, bool nativeTownProfile140)
        => JsonSerializer.Serialize(new
        {
            server = new { channelListen = direct.GameAddress + ":7001", advertiseIp = direct.GameAddress },
            protocol = new
            {
                showBootstrapChannel = true, gameOuterToken = "de509f65e9ccaae621cb7278fc2b8e6c",
                gameUpperHeader = "server16", gameUpperBodyCodec = "plaintext", gameUpperClientBodyCodec = "plaintext"
            },
            client = new
            {
                directory = client, initialGamePort = 0, localGmCommands = false, cloudDirect = true,
                nativePartyNotices = true, nativeTownProfile140
            }
        });

    internal static ProcessStartInfo CreateResourceStartInfo(string executable, string directory, IEnumerable<string> arguments)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("请重新打开登录器，并允许启动时的管理员授权。");
        // The desktop manifest requests elevation once, before showing the UI.
        // Its verified helpers inherit that token; starting a game never requests UAC again.
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    internal static async Task WaitForGameExitAsync(Process game)
    {
        // Process.WaitForExitAsync reopens a PID with ALL_ACCESS on Windows.
        // The desktop only needs to query and wait on its elevated game child.
        long expectedCreated = game.StartTime.ToUniversalTime().ToFileTimeUtc();
        using var handle = OpenProcess(0x00101000, false, game.Id); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 87) return; // The original PID has already exited.
            throw new Win32Exception(error);
        }
        if (!GetProcessTimes(handle, out long created, out _, out _, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (created != expectedCreated) return; // PID reused: the owned game already exited.
        using var wait = new ProcessExitWaitHandle(handle);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(wait,
            static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), completion, Timeout.Infinite, true);
        try { await completion.Task; }
        finally { registration.Unregister(null); }
    }

    private sealed class ProcessExitWaitHandle : WaitHandle
    {
        internal ProcessExitWaitHandle(SafeProcessHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    private static async Task VerifyClientAsync(string client, IProgress<string> progress)
    {
        foreach (var pin in ClientPins)
        {
            string path = Path.Combine(client, pin.Name);
            if (!File.Exists(path)) throw new FileNotFoundException("所选目录缺少匹配客户端文件。", pin.Name);
            progress.Report("正在校验客户端版本… " + pin.Name);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            if (actual != pin.Hash)
                throw new InvalidDataException("所选客户端版本不匹配，请选择当前 S9A1 使用的完整 100CN 客户端。文件 " + pin.Name);
        }
        foreach (string name in new[] { "Script.pvf", "sk.dat", "dstr.dat", "D3DX9_43.dll", "fmodex64.dll" })
            if (!File.Exists(Path.Combine(client, name))) throw new FileNotFoundException("客户端缺少必要文件。", name);
    }

    private static async Task VerifyToolsAsync(string tools)
    {
        string manifestPath = Path.Combine(tools, "cloud-tools.json");
        if (!File.Exists(manifestPath)) throw new FileNotFoundException("登录器缺少配套的 100CN 客户端兼容工具，请使用完整发布包。");
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var root = manifest.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("客户端兼容工具清单格式不匹配。");
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in root.GetProperty("files").EnumerateArray())
        {
            string path = file.GetProperty("path").GetString() ?? "";
            string hash = file.GetProperty("sha256").GetString() ?? "";
            if (!System.Text.RegularExpressions.Regex.IsMatch(path, "^(Launcher|ResourceCompatibility)/[A-Za-z0-9_.-]+$")
                || !found.Add(path)
                || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("客户端兼容工具清单包含非法条目。");
            await using var stream = new FileStream(Path.Combine(tools, path), FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream)), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("客户端兼容工具已损坏。" + path);
        }
        foreach (string name in new[]
        {
            "Launcher/DNF100Launcher.exe", "Launcher/DNF100DirectTransport.dll", "ResourceCompatibility/DNF100ResourceLauncher.exe",
            "ResourceCompatibility/DNF100ResourceLauncher.dll", "ResourceCompatibility/DNF100ResourceLauncher.deps.json",
            "ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"
        })
            if (!found.Contains(name)) throw new InvalidDataException("客户端兼容工具清单缺少配套文件。" + name);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited,
        out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);

    internal static void EnsureClientIdle(string clientDirectory)
    {
        string root = Path.GetFullPath(clientDirectory).TrimEnd(Path.DirectorySeparatorChar);
        foreach (string name in new[] { "DNF", "DNF100Launcher", "DNF100ResourceLauncher" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                string image;
                try { image = ReadImagePath(process.Id); }
                catch (InvalidDataException)
                {
                    if (process.HasExited) continue;
                    throw new IOException("无法确认游戏进程状态，请退出游戏后再更新。");
                }
                if (image.Equals(Path.Combine(root, "DNF.exe"), StringComparison.OrdinalIgnoreCase) ||
                    image.StartsWith(Path.Combine(root, "ClientTools") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("此客户端正在运行，请先退出游戏后再更新或登录。");
            }
        }
    }

    private static string ReadImagePath(int pid)
    {
        using var handle = OpenProcess(0x1000, false, pid);
        var path = new StringBuilder(32768);
        uint size = (uint)path.Capacity;
        if (handle.IsInvalid || !QueryFullProcessImageName(handle, 0, path, ref size))
            throw new InvalidDataException("无法核对本次启动的客户端完整路径。");
        return path.ToString();
    }
}
