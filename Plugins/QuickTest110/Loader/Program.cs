using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
#if BAKAL_CLOUD_LOADER
    private const string DllName = "DNF110BakalCompletion.dll";
#else
    private const string DllName = "DNF110QuickTest.dll";
#endif
    private const string ClientHash = "E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B";
    private const string WindowHookExport = "QuickTestMessageHook110";
    private static readonly string[] RequiredExports = ["InstallCompanion110", "CompanionStatus110", "QuickTestStatus110", WindowHookExport];

    public static int Main(string[] args)
    {
        StreamWriter? sessionLog = null;
        TextWriter? savedOut = null, savedError = null;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length > 0 && args[0] == "--window-load-self-test")
            {
                if (args.Length != 2 || !Path.IsPathFullyQualified(args[1]))
                    throw new LoaderException(2, "--window-load-self-test requires exactly one absolute DLL path.");
                return RunWindowLoadTests(Path.GetFullPath(args[1]));
            }
            if (args.Length > 0 && args[0] == "--window-probe-child")
            {
                if (args.Length != 2 || !Guid.TryParseExact(args[1], "N", out _))
                    throw new LoaderException(2, "Invalid private window-probe token.");
                return RunWindowProbeChild(args[1]);
            }
            Options options = Options.Parse(args);
            if (options.Help)
            {
#if BAKAL_CLOUD_LOADER
                Console.WriteLine("110CN 巴卡尔结算组件，由正式登录器启动。");
#else
                Console.WriteLine(
                    "QuickTestLoader110 [--client-dir <绝对路径>] [--dll <绝对路径>] [--pid <uint> --created-filetime <long>] [--in-place] [--no-follow] [--verify-only]\n" +
                    "QuickTestLoader110 --self-test\n" +
                    "QuickTestLoader110 --window-load-self-test <DLL绝对路径>\n" +
                    "默认 --in-place 不修改客户端目录，通过游戏主窗口消息线程安全加载 DNF110QuickTest.dll。\n" +
                    "热键（默认全关）：Ins=自动秒杀 | F8=单次点杀 | F9=锁血无敌 | F10=100倍伤害 | `=移速(镇x5/图x3)");
#endif
                return 0;
            }
            if (options.SelfTest) return PeImage.SelfTest();

#if BAKAL_CLOUD_LOADER
            if (options.Dll is null || (!options.VerifyOnly &&
                (!SamePath(options.Dll, Path.Combine(options.ClientDir, DllName)) ||
                 !options.InPlace || !options.NoFollow || !options.Pid.HasValue)))
                throw new LoaderException(2, "巴卡尔结算组件需要登录器指定的客户端目录、PID 和进程创建时间。");
#endif
            string dll = options.Dll ?? FindDll();
            using PinnedDll? pinned = options.InPlace ? new PinnedDll(dll) : null;
            string exe = Path.Combine(options.ClientDir, "DNF.exe");
            var image = pinned is null ? PeImage.Read(dll) : PeImage.Read(pinned.File);
            foreach (string name in RequiredExports) image.Export(name);
            string sourceHash = image.FileHash;
            if (Hash(dll) != sourceHash) throw new LoaderException(22, "Source DLL changed during PE verification.");
            pinned?.Verify(sourceHash);
            if (!Directory.Exists(options.ClientDir)) throw new LoaderException(11, $"客户端目录不存在：{options.ClientDir}");
            VerifyClientFile(exe, inspectPe: true);
            Console.WriteLine($"静态校验通过：x64 PE、4 个 110CN 导出、110CN DNF.exe SHA256 匹配。DLL SHA256={sourceHash}");
            if (options.VerifyOnly)
            {
                Console.WriteLine("VERIFY_ONLY: 未访问任何进程，未复制或加载 DLL。");
                return 0;
            }
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
                throw new LoaderException(12, "需要 Windows x64 环境。");

            string logDir = Path.Combine(AppContext.BaseDirectory, "Logs");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, $"quicktest110-loader-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            sessionLog = new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
            savedOut = Console.Out; savedError = Console.Error;
            object logGate = new();
            Console.SetOut(new SessionWriter(savedOut, sessionLog, logGate));
            Console.SetError(new SessionWriter(savedError, sessionLog, logGate));
            Console.WriteLine($"加载器日志：{logPath}");
            return Load(options, exe, dll, sourceHash, image, pinned);
        }
        catch (LoaderException error)
        {
            Console.Error.WriteLine($"ERROR {error.Code}: {error.Message}");
            return error.Code;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException or OverflowException or ArgumentException)
        {
            Console.Error.WriteLine($"ERROR 90: {error.GetType().Name}: {error.Message}");
            return 90;
        }
        finally
        {
            if (savedOut is not null) Console.SetOut(savedOut);
            if (savedError is not null) Console.SetError(savedError);
            sessionLog?.Dispose();
        }
    }

    private sealed class SessionWriter(TextWriter console, TextWriter file, object gate) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) { lock (gate) { console.Write(value); file.Write(value); } }
        public override void Write(string? value) { lock (gate) { console.Write(value); file.Write(value); } }
        public override void WriteLine(string? value) { lock (gate) { console.WriteLine(value); file.WriteLine(value); } }
        public override void Flush() { lock (gate) { console.Flush(); file.Flush(); } }
    }

    private static string FindDll()
    {
        string adjacent = Path.Combine(AppContext.BaseDirectory, DllName);
        if (File.Exists(adjacent)) return adjacent;
        string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", DllName));
        if (File.Exists(parent)) return parent;
        throw new LoaderException(10, $"未找到 {DllName}，请将其放在加载器旁或通过 --dll 指定绝对路径。");
    }

    private static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void VerifyClientFile(string exe, bool inspectPe = false, string expectedHash = ClientHash)
    {
        if (!File.Exists(exe) || Hash(exe) != expectedHash)
            throw new LoaderException(13, $"目标 DNF.exe 不存在或 SHA256 与已校验 110CN 客户端不匹配：{exe}");
        if (inspectPe) PeImage.Read(exe, requireDll: false);
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static int Load(Options options, string exe, string dll, string expectedHash, PeImage image, PinnedDll? pinned)
    {
        using Target target = options.Pid is uint pid
            ? Target.OpenExact(pid, options.CreatedFileTime!.Value, exe)
            : Target.Find(exe);
        void VerifyLoad() { target.Verify(exe); pinned?.Verify(expectedHash); }
        VerifyLoad();
        Console.WriteLine($"目标进程：PID={target.Pid}，启动时间={DateTime.FromFileTimeUtc(target.Created):O}，路径={exe}");
        string destination = options.InPlace ? dll : Path.Combine(options.ClientDir, DllName);
        RejectLoadedPlugin(target.Modules(), destination);
        if (options.InPlace)
        {
            Console.WriteLine($"原位安全加载（零改动客户端目录）：{destination}");
            VerifyLoad();
        }
        else if (File.Exists(destination))
        {
            if (Hash(destination) != expectedHash)
                throw new LoaderException(21, "目标目录已存在不同版本的插件 DLL，请先手动移除。");
        }
        else
        {
            VerifyLoad();
            string temporary = Path.Combine(options.ClientDir, $".{DllName}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(dll, temporary, overwrite: false);
                if (Hash(temporary) != expectedHash) throw new LoaderException(22, "复制期间源 DLL 发生变化。");
                VerifyLoad();
                File.Move(temporary, destination, overwrite: false);
            }
            finally
            {
                if (SamePath(Path.GetDirectoryName(temporary)!, options.ClientDir) && File.Exists(temporary)) File.Delete(temporary);
            }
        }
        if (Hash(destination) != expectedHash) throw new LoaderException(22, "目标 DLL 校验不一致。");
        VerifyLoad();
        WindowLoadResult windowResult = WindowLoad(target, destination, image, VerifyLoad);
        VerifyLoad();
        Console.WriteLine($"InstallCompanion110=0x{windowResult.InstallCode:X8}; CompanionStatus110=0x{windowResult.CompanionStatus:X8}; QuickTestStatus110=0x{windowResult.QuickStatus:X8}");
        VerifyInstalledResult(windowResult);
#if BAKAL_CLOUD_LOADER
        Console.WriteLine("110CN 巴卡尔结算组件已加载。");
#else
        Console.WriteLine("==================================================================");
        Console.WriteLine(" 110CN 本地测试插件加载成功！（全部开关默认关闭）");
        Console.WriteLine("   Ins  : 自动秒杀开关（副本定时清理敌怪，保护NPC/友方）");
        Console.WriteLine("   F8   : 单次点杀当前房敌对怪");
        Console.WriteLine("   F9   : 角色锁血无敌开关（开启自动补满血）");
        Console.WriteLine("   F10  : 伤害提升 100 倍开关（保留巴卡尔锁血与机制）");
        Console.WriteLine("   `    : 移速倍率开关（城镇 x5 / 副本 x3）");
        Console.WriteLine("==================================================================");
#endif
        Console.WriteLine($"LOAD_OK PID={target.Pid} CREATED_FILETIME={target.Created} INSTALLED=1 QUICK=0x{windowResult.QuickStatus:X8}");
        string nativeLog = Path.Combine(Path.GetDirectoryName(destination)!, $"quicktest110-{target.Pid}.log");
        Console.WriteLine($"原生日志：{nativeLog}");
        if (options.NoFollow)
        {
            Console.WriteLine("已按 --no-follow 结束加载器，插件继续在游戏中运行。");
            return 0;
        }
        Console.WriteLine("实时日志（按 Ctrl+C 仅关闭本窗口，不影响游戏内插件）：");
        FollowTail(target, nativeLog);
        return 0;
    }

    private static void VerifyInstalledResult(WindowLoadResult result)
    {
        if (result.InstallCode != 1 || result.CompanionStatus != 1 || result.QuickStatus != 1 || result.Error != 0)
            throw new LoaderException(31, $"原生插件安装状态异常（install=0x{result.InstallCode:X8}, companion=0x{result.CompanionStatus:X8}, quick=0x{result.QuickStatus:X8}, err={result.Error}），请查看日志并重启游戏后重试。");
    }

    private static void RejectLoadedPlugin(IEnumerable<Module> modules, string dll)
    {
        Module? existing = modules.FirstOrDefault(m =>
            Path.GetFileName(m.Path).Equals(DllName, StringComparison.OrdinalIgnoreCase) || SamePath(m.Path, dll));
        if (existing is not null)
            throw new LoaderException(21, $"插件已在该游戏进程中加载（{existing.Path}），无需重复加载。如需更新版本请重启游戏后再加载。");
    }

    private static void FollowTail(Target target, string path)
    {
        int stop = 0;
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; Interlocked.Exchange(ref stop, 1); };
        Console.CancelKeyPress += cancel;
        long position = 0;
        string partial = "";
        Decoder decoder = Encoding.UTF8.GetDecoder();
        bool warned = false;
        try
        {
            while (Volatile.Read(ref stop) == 0 && Native.WaitForSingleObject(target.Handle, 0) == 0x102)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        if (file.Length < position) { position = 0; partial = ""; decoder.Reset(); }
                        file.Position = position;
                        byte[] buffer = new byte[8192];
                        char[] characters = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
                        for (int chunk = 0; chunk < 8; chunk++)
                        {
                            int read = file.Read(buffer);
                            if (read == 0) break;
                            position += read;
                            int count = decoder.GetChars(buffer, 0, read, characters, 0, flush: false);
                            partial += new string(characters, 0, count);
                            int newline;
                            while ((newline = partial.IndexOf('\n')) >= 0)
                            {
                                Console.WriteLine(partial[..newline].TrimEnd('\r').TrimStart('\uFEFF'));
                                partial = partial[(newline + 1)..];
                            }
                            if (partial.Length > 65536) partial = "";
                        }
                        warned = false;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (!warned) Console.Error.WriteLine($"[日志] 暂时无法读取：{e.Message}");
                    warned = true;
                }
                Thread.Sleep(250);
            }
            Console.WriteLine(Volatile.Read(ref stop) != 0
                ? "已停止日志观察；插件仍在游戏进程中运行。"
                : "游戏进程已退出，日志观察结束。");
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private sealed record Options(string ClientDir, string? Dll, bool VerifyOnly, bool SelfTest, bool Help,
        uint? Pid, long? CreatedFileTime, bool NoFollow, bool InPlace)
    {
        public static Options Parse(string[] args)
        {
            string client = @"C:\Games\110CN\110CN";
            string? dll = null;
            bool verify = false, self = false, help = false;
            uint? pid = null;
            long? created = null;
            bool noFollow = false, inPlace = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (!seen.Add(arg)) throw new LoaderException(2, $"Duplicate option: {arg}");
                switch (arg)
                {
                    case "--client-dir": client = Value(args, ref i); break;
                    case "--dll": dll = Value(args, ref i); break;
                    case "--verify-only": verify = true; break;
                    case "--self-test": self = true; break;
                    case "--help": help = true; break;
                    case "--pid":
                        if (!uint.TryParse(Value(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture, out uint parsedPid) || parsedPid == 0)
                            throw new LoaderException(2, "--pid requires a nonzero unsigned decimal process ID.");
                        pid = parsedPid;
                        break;
                    case "--created-filetime":
                        if (!long.TryParse(Value(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture, out long parsedCreated) || parsedCreated <= 0)
                            throw new LoaderException(2, "--created-filetime requires a positive decimal FILETIME.");
                        created = parsedCreated;
                        break;
                    case "--no-follow": noFollow = true; break;
                    case "--in-place": inPlace = true; break;
                    default: throw new LoaderException(2, $"Unknown option: {arg}");
                }
            }
            if (self && args.Length != 1) throw new LoaderException(2, "--self-test must be used alone.");
            if (help && args.Length != 1) throw new LoaderException(2, "--help must be used alone.");
            if (pid.HasValue != created.HasValue) throw new LoaderException(2, "--pid and --created-filetime must be specified together.");
            if (inPlace && dll is null) throw new LoaderException(2, "--in-place requires an explicit absolute --dll path.");
            if (!Path.IsPathFullyQualified(client) || (dll is not null && !Path.IsPathFullyQualified(dll)))
                throw new LoaderException(2, "--client-dir and --dll require absolute paths.");
            client = Path.TrimEndingDirectorySeparator(Path.GetFullPath(client));
            if (dll is not null) dll = Path.GetFullPath(dll);
            return new(client, dll, verify, self, help, pid, created, noFollow, inPlace);
        }

        private static string Value(string[] args, ref int i)
        {
            if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new LoaderException(2, "Missing option value.");
            return args[i];
        }
    }

    private sealed class LoaderException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }

    private sealed record Module(nint Base, uint Size, string Path);

    private sealed class Target(uint pid, long created, SafeKernelHandle handle) : IDisposable
    {
        public uint Pid { get; } = pid;
        public long Created { get; } = created;
        public SafeKernelHandle Handle { get; } = handle;

        public static Target OpenExact(uint pid, long created, string exe)
        {
            if (pid == 0 || created <= 0) throw new LoaderException(2, "Exact process identity requires nonzero PID and positive FILETIME.");
            SafeKernelHandle handle = Native.OpenProcess(0x0010 | 0x0400 | 0x1000 | 0x100000, false, pid);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new LoaderException(20, $"无法打开指定 PID={pid}（Win32 {error}）。");
            }
            var target = new Target(pid, created, handle);
            try { target.Verify(exe); return target; }
            catch { target.Dispose(); throw; }
        }

        public static Target Find(string exe)
        {
            var matches = new List<(uint Pid, long Created)>();
            foreach (Process process in Process.GetProcessesByName("DNF"))
            {
                using (process)
                using (SafeKernelHandle query = Native.OpenProcess(0x1000 | 0x100000, false, (uint)process.Id))
                {
                    if (query.IsInvalid)
                        throw new LoaderException(20, "无法检查运行中的 DNF.exe 进程，请以与游戏相同的管理员权限运行加载器。");
                    string path = QueryPath(query);
                    if (SamePath(path, exe)) matches.Add(((uint)process.Id, Creation(query)));
                }
            }
            if (matches.Count == 0)
                throw new LoaderException(20, $"未找到正在运行的 110CN 游戏进程：{exe}。请先启动游戏进入城镇。");
            if (matches.Count > 1)
                throw new LoaderException(20, $"发现 {matches.Count} 个同路径 DNF.exe 进程，请使用 --pid 和 --created-filetime 精确指定。");
            var match = matches[0];
            SafeKernelHandle handle = Native.OpenProcess(0x0010 | 0x0400 | 0x1000 | 0x100000, false, match.Pid);
            if (handle.IsInvalid) { handle.Dispose(); Native.Fail("OpenProcess"); }
            var target = new Target(match.Pid, match.Created, handle);
            try { target.Verify(exe); return target; }
            catch { target.Dispose(); throw; }
        }

        public void Verify(string exe)
        {
            if (Native.WaitForSingleObject(Handle, 0) != 0x102 || Creation(Handle) != Created || !SamePath(QueryPath(Handle), exe))
                throw new LoaderException(27, "选定游戏进程已退出或身份已变化，停止操作。");
            VerifyClientFile(exe);
            if (Native.WaitForSingleObject(Handle, 0) != 0x102 || Creation(Handle) != Created)
                throw new LoaderException(27, "校验期间游戏进程已退出。");
        }

        public List<Module> Modules()
        {
            SafeKernelHandle? snapshot = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                snapshot = Native.CreateToolhelp32Snapshot(0x08 | 0x10, Pid);
                if (!snapshot.IsInvalid) break;
                int error = Marshal.GetLastWin32Error();
                snapshot.Dispose();
                snapshot = null;
                if (error != 24) throw new Win32Exception(error, "CreateToolhelp32Snapshot");
                Thread.Sleep(20);
            }
            if (snapshot is null || snapshot.IsInvalid) throw new LoaderException(28, "模块快照重试后仍不可用。");
            using (snapshot)
            {
                var modules = new List<Module>();
                var entry = new Native.ModuleEntry { Size = (uint)Marshal.SizeOf<Native.ModuleEntry>() };
                if (!Native.Module32FirstW(snapshot, ref entry)) Native.Fail("Module32FirstW");
                do
                {
                    if (entry.ProcessId != Pid || entry.ExePath.Length == 0 || entry.ExePath.Length >= 259)
                        throw new LoaderException(28, "模块快照路径缺失或截断。");
                    modules.Add(new(entry.Base, entry.BaseSize, entry.ExePath));
                    entry.Size = (uint)Marshal.SizeOf<Native.ModuleEntry>();
                } while (Native.Module32NextW(snapshot, ref entry));
                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw new Win32Exception(error, "Module32NextW");
                return modules;
            }
        }

        private static string QueryPath(SafeKernelHandle handle)
        {
            var path = new StringBuilder(32768);
            uint length = (uint)path.Capacity;
            if (!Native.QueryFullProcessImageNameW(handle, 0, path, ref length)) Native.Fail("QueryFullProcessImageNameW");
            return path.ToString();
        }

        private static long Creation(SafeKernelHandle handle)
        {
            if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _)) Native.Fail("GetProcessTimes");
            return created;
        }

        public void Dispose() => Handle.Dispose();
    }

    private sealed class SafeKernelHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => Native.CloseHandle(handle);
    }

    private static class Native
    {
        public static void Fail(string operation) => throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeKernelHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool QueryFullProcessImageNameW(SafeKernelHandle process, uint flags, StringBuilder path, ref uint size);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetProcessTimes(SafeKernelHandle process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(SafeKernelHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)] public static extern nint GetProcAddress(nint module, string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern uint GetModuleFileNameW(nint module, StringBuilder name, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool CloseHandle(nint handle);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeKernelHandle CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool Module32FirstW(SafeKernelHandle snapshot, ref ModuleEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool Module32NextW(SafeKernelHandle snapshot, ref ModuleEntry entry);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ModuleEntry
        {
            public uint Size, ModuleId, ProcessId, GlobalUsage, ProcessUsage;
            public nint Base;
            public uint BaseSize;
            public nint ModuleHandle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ModuleName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExePath;
        }
    }

    private sealed class PeImage
    {
        private sealed record Section(uint Rva, uint VirtualSize, uint Raw, uint RawSize, uint Flags);
        private readonly byte[] data;
        private readonly List<Section> sections = [];
        private readonly Dictionary<string, uint> exports = new(StringComparer.Ordinal);
        public uint SizeOfImage { get; }
        public string FileHash => Convert.ToHexString(SHA256.HashData(data));
        private readonly uint headers;

        public static PeImage Read(string path, bool requireDll = true) => new(File.ReadAllBytes(path), requireDll);
        public static PeImage Read(FileStream file)
        {
            file.Position = 0;
            byte[] bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            return new(bytes);
        }

        private PeImage(byte[] bytes, bool requireDll = true)
        {
            data = bytes;
            if (U16(0) != 0x5A4D) Bad("DOS header");
            int pe = checked((int)U32(0x3C));
            if (U32(pe) != 0x4550 || U16(pe + 4) != 0x8664) Bad("PE signature or x64 machine");
            int count = U16(pe + 6), optionalSize = U16(pe + 20), optional = checked(pe + 24);
            if (count is < 1 or > 96 || optionalSize < 120 || U16(optional) != 0x20B) Bad("PE32+ optional header");
            if (requireDll && (U16(pe + 22) & 0x2000) == 0) Bad("DLL characteristic");
            Span(optional, optionalSize);
            SizeOfImage = U32(optional + 56);
            headers = U32(optional + 60);
            if (headers == 0 || headers > data.Length || SizeOfImage < headers) Bad("image sizes");
            int table = checked(optional + optionalSize);
            Span(table, checked(count * 40));
            for (int i = 0; i < count; i++)
            {
                int offset = table + i * 40;
                var section = new Section(U32(offset + 12), U32(offset + 8), U32(offset + 20), U32(offset + 16), U32(offset + 36));
                if ((ulong)section.Rva + Math.Max(section.VirtualSize, section.RawSize) > SizeOfImage) Bad("section image bounds");
                Span(checked((int)section.Raw), checked((int)section.RawSize));
                sections.Add(section);
            }
            if (U32(optional + 108) == 0) return;
            uint exportRva = U32(optional + 112), exportSize = U32(optional + 116);
            if (exportRva == 0) return;
            if (exportSize < 40 || (ulong)exportRva + exportSize > SizeOfImage) Bad("export directory bounds");
            int directory = Map(exportRva, 40);
            uint functions = U32(directory + 20), names = U32(directory + 24);
            if (functions > 65536 || names > functions) Bad("export counts");
            int functionTable = Map(U32(directory + 28), checked((int)functions * 4));
            int nameTable = Map(U32(directory + 32), checked((int)names * 4));
            int ordinals = Map(U32(directory + 36), checked((int)names * 2));
            for (int i = 0; i < names; i++)
            {
                uint nameRva = U32(nameTable + i * 4);
                string name = Name(nameRva);
                ushort ordinal = U16(ordinals + i * 2);
                if (ordinal >= functions) Bad("export ordinal");
                uint rva = U32(functionTable + ordinal * 4);
                if (RequiredExports.Contains(name, StringComparer.Ordinal))
                {
                    if (rva >= exportRva && (ulong)rva < (ulong)exportRva + exportSize) Bad("forwarded required export");
                    if (!sections.Any(s => (s.Flags & 0x20000000) != 0 && rva >= s.Rva && (ulong)rva < (ulong)s.Rva + s.RawSize)) Bad("required export is not executable");
                    Map(rva, 1);
                    if (!exports.TryAdd(name, rva)) Bad("duplicate required export");
                }
            }
        }

        public uint Export(string name) => exports.TryGetValue(name, out uint rva) ? rva : throw new InvalidDataException($"Missing required export: {name}");
        private static void Bad(string reason) => throw new InvalidDataException($"Invalid x64 PE: {reason}.");
        private ReadOnlySpan<byte> Span(int start, int count)
        {
            if (start < 0 || count < 0 || start > data.Length - count) Bad("truncated file");
            return data.AsSpan(start, count);
        }
        private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Span(offset, 2));
        private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Span(offset, 4));
        private int Map(uint rva, int count)
        {
            if (count < 0) Bad("RVA length");
            if (rva < headers && (ulong)rva + (uint)count <= headers) { Span((int)rva, count); return (int)rva; }
            Section[] matches = sections.Where(s => rva >= s.Rva && (ulong)rva + (uint)count <= (ulong)s.Rva + s.RawSize).ToArray();
            if (matches.Length != 1) Bad("unmapped or ambiguous RVA");
            int offset = checked((int)((ulong)matches[0].Raw + rva - matches[0].Rva));
            Span(offset, count);
            return offset;
        }
        private string Name(uint rva)
        {
            var bytes = new List<byte>();
            for (int i = 0; i < 256; i++)
            {
                byte value = data[Map(checked(rva + (uint)i), 1)];
                if (value == 0) return Encoding.ASCII.GetString(bytes.ToArray());
                if (value > 127) Bad("non-ASCII export name");
                bytes.Add(value);
            }
            Bad("unterminated export name");
            return "";
        }

        public static int SelfTest()
        {
            byte[] Vector()
            {
                byte[] b = new byte[0x1200];
                void W16(int o, ushort n) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(o, 2), n);
                void W32(int o, uint n) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o, 4), n);
                W16(0, 0x5A4D); W32(0x3C, 0x80); W32(0x80, 0x4550); W16(0x84, 0x8664);
                W16(0x86, 1); W16(0x94, 0xF0); W16(0x96, 0x2022); W16(0x98, 0x20B);
                W32(0xD0, 0x2000); W32(0xD4, 0x200); W32(0x104, 16); W32(0x108, 0x1100); W32(0x10C, 0x100);
                W32(0x190, 0x1000); W32(0x194, 0x1000); W32(0x198, 0x1000); W32(0x19C, 0x200); W32(0x1AC, 0x60000020);
                W32(0x314, (uint)RequiredExports.Length); W32(0x318, (uint)RequiredExports.Length); W32(0x31C, 0x1150); W32(0x320, 0x1160); W32(0x324, 0x1170);
                for (int i = 0; i < RequiredExports.Length; i++)
                {
                    W32(0x350 + i * 4, (uint)(0x1500 + i * 16));
                    W32(0x360 + i * 4, (uint)(0x1180 + i * 48));
                    W16(0x370 + i * 2, (ushort)i);
                    Encoding.ASCII.GetBytes(RequiredExports[i]).CopyTo(b, 0x380 + i * 48);
                }
                return b;
            }
            int passed = 0;
            void Reject(string name, Action<byte[]> mutate)
            {
                byte[] b = Vector(); mutate(b);
                try { var p = new PeImage(b); foreach (string export in RequiredExports) p.Export(export); }
                catch (Exception e) when (e is InvalidDataException or OverflowException) { passed++; Console.WriteLine($"PASS {name}"); return; }
                throw new InvalidDataException($"Self-test accepted invalid input: {name}");
            }
            var good = new PeImage(Vector());
            if (good.SizeOfImage != 0x2000 || good.Export("InstallCompanion110") != 0x1500) throw new InvalidDataException("Valid vector failed.");
            foreach (string export in RequiredExports) good.Export(export);
            passed++; Console.WriteLine("PASS valid x64 DLL/export vector");
            Reject("wrong machine", b => b[0x84] = 0x4C);
            Reject("PE32 optional header", b => b[0x99] = 0x01);
            Reject("missing DLL characteristic", b => b[0x97] = 0);
            Reject("truncated section data", b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x198, 4), 0x2000));
            Reject("forwarded required export", b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x350, 4), 0x1180));
            Reject("export outside image", b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x350, 4), 0x3000));
            Reject("non executable export section", b => b[0x1AF] = 0x40);
            Reject("bad export ordinal", b => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x370, 2), (ushort)RequiredExports.Length));
            Reject("missing required export", b => b[0x380] = (byte)'X');
            Reject("missing window-hook export", b => b[0x410] = (byte)'X');
            Reject("DOS offset overflow", b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x3C, 4), uint.MaxValue));
            Console.WriteLine($"SELF_TEST: {passed} pure PE checks passed.");
            return 0;
        }
    }
}
