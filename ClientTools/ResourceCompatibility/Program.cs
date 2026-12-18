using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class Program
{
    internal static readonly string LauncherHash = LauncherBuildPin.SHA256.ToUpperInvariant();
    private static readonly bool ExternalResourcePaths = LauncherBuildPin.ResourcePathsExternal;
    internal const string ClientHash = "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B";
    private static string logPath = "";
    internal readonly record struct Options(string Client, string Delegate, string Project, bool ServerVerified, bool CheckOnly,
        string? CloudPipe = null, string? CloudNonce = null);

    internal static int Main(string[] args)
    {
        try
        {
            if (args.SequenceEqual(new[] { "--self-test" })) return SelfTests.Run();
            var options = Parse(args);
            Directory.CreateDirectory(Path.Combine(options.Project, "runtime", "logs"));
            logPath = Path.Combine(options.Project, "runtime", "logs", "texture-path-latest.log");
            // Check-only stops before even enumerating or opening a process.
            if (options.CheckOnly)
            {
                File.WriteAllText(logPath, "", new UTF8Encoding(false));
                using var pins = VerifyPins(options);
                Log("CHECK_ONLY_OK 固定启动器、客户端与 FMOD SHA256、ImagePacks2/Music/SoundPacks 资源目录及实例配置均通过；未访问或启动任何进程。");
                Console.WriteLine("静态检查通过，未访问、启动或修改任何游戏进程。");
                return 0;
            }
            string lockKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(options.Client.ToUpperInvariant())))[..24];
            using var mutex = new Mutex(false, @"Local\DNF100ResourceLauncher_" + lockKey);
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException("本客户端的资源兼容启动已经在执行，请等待本次启动完成。");
            try
            {
                File.WriteAllText(logPath, "", new UTF8Encoding(false));
                using var pins = VerifyPins(options);
                return Launch(options);
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception error)
        {
            string reason = "客户端资源及经验兼容启动失败：" + error.Message;
            try { Log("ERROR " + error); } catch { }
            Console.Error.WriteLine(reason);
            if (logPath.Length != 0) Console.Error.WriteLine("日志：" + logPath);
            return 1;
        }
    }

    internal static Options Parse(string[] args)
    {
        string? client = null, launcher = null, project = null, cloudPipe = null, cloudNonce = null;
        bool server = false, check = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            if (!seen.Add(args[i])) throw new ArgumentException("启动参数重复：" + args[i]);
            switch (args[i])
            {
                case "--client-dir": client = Value(args, ref i); break;
                case "--delegate-launcher": launcher = Value(args, ref i); break;
                case "--project": project = Value(args, ref i); break;
                case "--server-verified": server = true; break;
                case "--cloud-verified": cloudPipe = Value(args, ref i); break;
                case "--cloud-nonce": cloudNonce = Value(args, ref i); break;
                case "--check-only": check = true; break;
                default: throw new ArgumentException("不支持的启动参数：" + args[i]);
            }
        }
        if (client is null || launcher is null || project is null)
            throw new ArgumentException("必须指定 --client-dir ABS --delegate-launcher ABS --project ABS；检查时添加 --check-only。");
        client = Absolute(client);
        launcher = Absolute(launcher);
        project = Absolute(project);
        if (SamePath(launcher, Path.Combine(client, "DNF.exe"))) throw new ArgumentException("代理启动器不能指向游戏程序 DNF.exe。");
        if (Environment.ProcessPath is { } own && SamePath(launcher, own)) throw new ArgumentException("代理启动器不能指向兼容工具自身。");
        _ = ResourceRoot(client);
        if ((cloudPipe is null) != (cloudNonce is null)) throw new ArgumentException("云服就绪交接参数不完整。");
        return new Options(client, launcher, project, server, check, cloudPipe, cloudNonce);
    }
    private static string Value(string[] args, ref int i)
    {
        if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("启动参数缺少路径值。");
        return args[i];
    }
    internal static string Absolute(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("必须使用完整绝对路径：" + path);
        if (path.Contains('\0')) throw new ArgumentException("路径中存在非法字符。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    internal static string ResourceRoot(string client)
    {
        string root = Absolute(client);
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
        if (root.Length > 512) throw new ArgumentException("客户端资源根目录超过 512 个 UTF-16 字符，拒绝启动。");
        return root;
    }
    internal static bool SamePath(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    internal static void Log(string value)
    {
        if (logPath.Length != 0) File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {value}{Environment.NewLine}", new UTF8Encoding(false));
    }

    private sealed class PinnedFiles : IDisposable
    {
        internal readonly List<FileStream> Streams = [];
        public void Dispose() { foreach (var stream in Streams) stream.Dispose(); }
    }
    internal static FileStream OpenPinnedLauncher(string path) => OpenPinnedFile(Absolute(path), LauncherHash, "固定代理启动器");

    private static FileStream OpenPinnedFile(string path, string expected, string name)
    {
        // Retain the read-only handle on success so Windows rejects writes,
        // deletion and replacement until ownership monitoring ends.
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
        try
        {
            string actual = Convert.ToHexString(SHA256.HashData(file));
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new InvalidDataException($"{name} SHA256 不匹配，拒绝运行。期望={expected} 实际={actual}");
            Log($"PIN_OK name={name} sha256={actual} path={path}");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static PinnedFiles VerifyPins(Options options)
    {
        if (!Directory.Exists(options.Client)) throw new DirectoryNotFoundException("客户端目录不存在：" + options.Client);
        if (!Directory.Exists(Path.Combine(options.Client, "ImagePacks2"))) throw new DirectoryNotFoundException("客户端缺少 ImagePacks2 资源目录。");
        if (!Directory.Exists(Path.Combine(options.Client, "Music"))) throw new DirectoryNotFoundException("客户端缺少 Music 资源目录。");
        if (!Directory.Exists(Path.Combine(options.Client, "SoundPacks"))) throw new DirectoryNotFoundException("客户端缺少 SoundPacks 资源目录。");
        using var configuration = JsonDocument.Parse(File.ReadAllText(Path.Combine(options.Project, "runtime", "config", "instance.json")));
        string configured = configuration.RootElement.GetProperty("client").GetProperty("directory").GetString() ?? "";
        if (configured.Length == 0 || !SamePath(Path.GetFullPath(configured, options.Project), options.Client))
            throw new InvalidDataException("实例配置的客户端目录与 --client-dir 不一致，拒绝委托启动。");
        var pins = new PinnedFiles();
        try
        {
            pins.Streams.Add(OpenPinnedLauncher(options.Delegate));
            foreach (var pin in new[] { (Path: Path.Combine(options.Client, "DNF.exe"), Hash: ClientHash, Name: "DNF.exe"), (Path: Path.Combine(options.Client, "fmodex64.dll"), Hash: MusicAbsolutePathCompatibility.ModuleSha256, Name: "fmodex64.dll") })
                pins.Streams.Add(OpenPinnedFile(pin.Path, pin.Hash, pin.Name));
            return pins;
        }
        catch { pins.Dispose(); throw; }
    }

    internal static bool TryPatchLiveTarget(Func<long> verifyExit, params Action[] installs)
    {
        bool TryStage(Action install)
        {
            // This delegate must verify the retained handle's exact PID and
            // creation time before returning its exit time, never cached state.
            if (verifyExit() != 0) return false;
            try { install(); }
            catch (Exception error)
            {
                // Installation keeps its strict lineage and transaction checks.
                // A dead bootstrap no longer blocks its live, owned descendant;
                // live failures and failed identity rechecks still propagate.
                if (error is SoundPathCompatibility.TransactionFailure { KeepCode: true }) throw;
                if (verifyExit() != 0) return false;
                throw;
            }
            return true;
        }
        return installs.All(TryStage) && verifyExit() == 0;
    }

    internal static string[] BuildDelegateArguments(string project, bool serverVerified, bool resourcePathsExternal,
        string? cloudPipe = null, string? cloudNonce = null)
    {
        var arguments = new List<string> { "--project", project };
        if (serverVerified) arguments.Add("--server-verified");
        if (resourcePathsExternal) arguments.Add(ResourcePathOwnership.ExternalArgument);
        if (cloudPipe is not null)
        {
            arguments.Add("--cloud-verified"); arguments.Add(cloudPipe);
            arguments.Add("--cloud-nonce"); arguments.Add(cloudNonce!);
        }
        return arguments.ToArray();
    }

    private static int Launch(Options options)
    {
        string clientImage = Path.Combine(options.Client, "DNF.exe");
        Ownership.RejectExisting(clientImage);
        var music = MusicResourcePath.Prepare(options.Client, Log);
        var start = new ProcessStartInfo(options.Delegate) { UseShellExecute = false, WorkingDirectory = options.Client, CreateNoWindow = true };
        foreach (string argument in BuildDelegateArguments(options.Project, options.ServerVerified, LauncherBuildPin.ResourcePathsExternal,
            options.CloudPipe, options.CloudNonce))
            start.ArgumentList.Add(argument);
        var owned = new List<OwnedProcess>();
        using var delegated = Process.Start(start) ?? throw new InvalidOperationException("无法启动固定代理启动器。");
        try
        {
            // Process.Start retains the created process handle. Compare its
            // creation time as well, so reopening by PID cannot substitute a
            // same-path process after a fast exit and PID reuse.
            long delegatedCreated = delegated.StartTime.ToUniversalTime().ToFileTimeUtc();
            var handle = Native.OpenProcess(Native.Query, false, delegated.Id);
            if (handle.IsInvalid) { handle.Dispose(); throw Native.Error("无法确认新启动代理的身份"); }
            var native = Native.Identity(handle);
            if (native.Exited != 0 || native.Created != delegatedCreated || !SamePath(native.Image, options.Delegate))
            { handle.Dispose(); throw new InvalidDataException("新代理进程身份不匹配或已退出。"); }
            var entry = Native.Snapshot().SingleOrDefault(e => e.Pid == delegated.Id);
            if (entry.Pid != delegated.Id || entry.Parent != Environment.ProcessId)
            { handle.Dispose(); throw new InvalidDataException("代理进程不属于当前兼容工具的直接子进程。"); }
            var root = new OwnedProcess(new Identity(delegated.Id, (int)entry.Parent, native.Created, native.Image), handle, null);
            root.Verify(true);
            owned.Add(root);
            Log($"DELEGATE_STARTED pid={delegated.Id} createdFileTime={native.Created} image={native.Image} clientRoot={options.Client}");
            var clock = Stopwatch.StartNew();
            long readySince = -1;
            long? firstClientSeenMs = null;
            while (clock.ElapsedMilliseconds < ClientStartupTimeouts.ResourceDeadline(firstClientSeenMs))
            {
                foreach (var node in owned) node.Verify(false);
                int beforeDiscover = owned.Count;
                Ownership.Discover(owned, clientImage);
                if (firstClientSeenMs is null && owned.Any(n => n.IsClient))
                    firstClientSeenMs = clock.ElapsedMilliseconds;
                if (owned.Count != beforeDiscover) readySince = -1;
                foreach (var target in owned.Where(n => n.IsClient && n.Exited == 0 && !n.Patched))
                {
                    bool live = TryPatchLiveTarget(
                        () => { target.Verify(false); return target.Exited; },
                        () => SoundPathCompatibility.TryInstall(target, ResourceRoot(options.Client)),
                        () => NpkCompatibility.TryInstall(target, ResourceRoot(options.Client)),
                        () => music.ReportReady(target),
                        () => {
                            if (!ExternalResourcePaths) { ExperienceCompatibility.TryInstall(target); return; }
                            bool ready = LauncherStartupReadiness.RunWhenReady(options.Project,
                                new(1, root.Identity.Pid, root.Identity.Created, target.Identity.Pid, target.Identity.Created, target.Identity.Image),
                                () => ExperienceCompatibility.TryInstall(target));
                            if (!ready && !target.ExperienceWaitingLogged)
                            {
                                target.ExperienceWaitingLogged = true;
                                Log($"WAIT_LAUNCHER_EXPERIENCE_HANDOFF pid={target.Identity.Pid}; 等待本次固定启动器完成全部安装并交接，尚未验证或写入经验入口。");
                            }
                        });
                    if (!live)
                        Log($"OWNED_CLIENT_EXITED_DURING_RESOURCE_WAIT pid={target.Identity.Pid} createdFileTime={target.Identity.Created} exitFileTime={target.Exited}; 保留持有句柄用于后代归属校验，继续等待存活客户端。");
                }
                var active = owned.Where(n => n.IsClient && n.Exited == 0).ToArray();
                bool patched = active.Length > 0 && active.All(n => n.Patched);
                bool window = false;
                if (patched)
                {
                    foreach (var node in active)
                    {
                        try
                        {
                            using var process = Process.GetProcessById(node.Identity.Pid);
                            node.Verify(true);
                            process.Refresh();
                            window |= process.MainWindowHandle != 0;
                        }
                        catch
                        {
                            node.Verify(false);
                            if (node.Exited == 0) throw;
                        }
                    }
                }
                if (patched && window)
                {
                    if (readySince < 0) readySince = clock.ElapsedMilliseconds;
                    // Continue discovering descendants briefly after the first
                    // window: the bootstrap may create its main DNF child here.
                    if (clock.ElapsedMilliseconds - readySince >= 2000)
                    {
                        Log($"RESOURCE_STARTUP_READY clients={active.Length} elapsedMs={clock.ElapsedMilliseconds}; 所有存活的已归属 DNF 均完成贴图、音乐与音效路径修正且游戏窗口已打开。");
                        return 0;
                    }
                }
                else readySince = -1;
                if (delegated.HasExited)
                {
                    if (patched && delegated.ExitCode == 0)
                    { Log($"DELEGATE_EXIT_OK exitCode=0 clients={active.Length}"); return 0; }
                    throw new InvalidOperationException($"代理启动器已退出（退出码 {delegated.ExitCode}），客户端尚未完成资源路径兼容。");
                }
                Thread.Sleep(patched ? 250 : 50);
            }
            throw new TimeoutException(firstClientSeenMs.HasValue
                ? "已发现本次启动的客户端，等待启动器交接、资源兼容和游戏窗口就绪超时，请查看日志。"
                : "60 秒内未找到固定启动器新建的本项目 DNF 后代进程，拒绝附加其它游戏。");
        }
        finally
        {
            // Successful executable storage belongs to that client until exit.
            // Sound installation alone fails closed if original calls cannot
            // be restored, using the retained exact-identity process handle.
            foreach (var node in owned) node.Dispose();
        }
    }
}
