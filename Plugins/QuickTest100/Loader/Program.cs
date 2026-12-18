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
    private const string DllName = "DNF100QuickTest.dll";
    private const string ClientHash = "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B";
    private const string WindowHookExport = "QuickTestMessageHook100";
    private static readonly string[] RequiredExports = ["InstallCompanion100", "CompanionStatus100", "QuickTestStatus100", WindowHookExport];

    public static int Main(string[] args)
    {
        StreamWriter? sessionLog = null;
        TextWriter? savedOut = null, savedError = null;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length > 0 && args[0] == "--loader-options-self-test")
            {
                if (args.Length != 1) throw new LoaderException(2, "--loader-options-self-test must be used alone.");
                return RunLoaderOptionsTests();
            }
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
            if (args.Length > 0 && args[0] == "--remote-load-self-test")
            {
                if (args.Length != 2 || !Path.IsPathFullyQualified(args[1]))
                    throw new LoaderException(2, "--remote-load-self-test requires exactly one absolute DLL path.");
                return RunRemoteLoadTests(Path.GetFullPath(args[1]));
            }
            Options options = Options.Parse(args);
            if (options.Help)
            {
                Console.WriteLine("QuickTestLoader [--client-dir <absolute path>] [--dll <absolute path>] [--pid <uint> --created-filetime <long>] [--in-place] [--no-follow] [--verify-only]\nQuickTestLoader --self-test\nQuickTestLoader --loader-options-self-test (checks arguments, this test process identity, and its temporary DLL lock)\nQuickTestLoader --window-load-self-test <absolute DLL path> (creates only its own hidden helper process)\nQuickTestLoader --remote-load-self-test <absolute DLL path> (loads only into this test process)\n--pid 与 --created-filetime 必须成对使用；指定目标失败时不会搜索其他进程。\n--in-place 要求显式绝对 --dll 路径，直接加载该文件并将原生日志保存在 DLL 目录。\n--no-follow 在安装成功后退出；默认继续显示本 PID 日志。\n正常加载通过选定游戏窗口的消息线程进行；测试模式和 --verify-only 不加载游戏。");
                return 0;
            }
            if (options.SelfTest) return PeImage.SelfTest();
            string dll = options.Dll ?? FindDll();
            using PinnedDll? pinned = options.InPlace ? new PinnedDll(dll) : null;
            string exe = Path.Combine(options.ClientDir, "DNF.exe");
            var image = pinned is null ? PeImage.Read(dll) : PeImage.Read(pinned.File);
            foreach (string name in RequiredExports) image.Export(name);
            string sourceHash = image.FileHash;
            if (Hash(dll) != sourceHash) throw new LoaderException(22, "Source DLL changed during PE verification.");
            pinned?.Verify(sourceHash);
            if (!Directory.Exists(options.ClientDir)) throw new LoaderException(11, "Client directory does not exist.");
            VerifyClientFile(exe, inspectPe: true);
            Console.WriteLine($"Static verification OK: x64 PE, required exports, C1 executable SHA256. DLL SHA256={sourceHash}");
            if (options.VerifyOnly)
            {
                Console.WriteLine("VERIFY_ONLY: no process access, no copying, no loading.");
                return 0;
            }
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
                throw new LoaderException(12, "Loading requires Windows and an x64 loader process.");
            string logDir = Path.Combine(AppContext.BaseDirectory, "Logs");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, $"quicktest-loader-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            sessionLog = new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
            savedOut = Console.Out; savedError = Console.Error;
            object logGate = new();
            Console.SetOut(new SessionWriter(savedOut, sessionLog, logGate));
            Console.SetError(new SessionWriter(savedError, sessionLog, logGate));
            Console.WriteLine($"加载日志：{logPath}");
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
        string artifacts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "artifacts", DllName));
        if (File.Exists(artifacts)) return artifacts;
        throw new LoaderException(10, $"Place {DllName} beside the loader, or specify --dll with its absolute path.");
    }

    private static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void VerifyClientFile(string exe, bool inspectPe = false, string expectedHash = ClientHash)
    {
        if (!File.Exists(exe) || Hash(exe) != expectedHash)
            throw new LoaderException(13, "DNF.exe is missing or its SHA256 does not match the pinned C1 executable.");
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
        Console.WriteLine($"Target: PID={target.Pid}, started={DateTime.FromFileTimeUtc(target.Created):O}, path={exe}");
        string destination = options.InPlace ? dll : Path.Combine(options.ClientDir, DllName);
        RejectLoadedPlugin(target.Modules(), destination);
        if (options.InPlace)
        {
            Console.WriteLine($"原位加载：{destination}");
            VerifyLoad();
        }
        else if (File.Exists(destination))
        {
            if (Hash(destination) != expectedHash)
                throw new LoaderException(21, "A different DLL already occupies the destination. Remove the old test DLL explicitly before loading; it will not be overwritten.");
        }
        else
        {
            VerifyLoad();
            string temporary = Path.Combine(options.ClientDir, $".{DllName}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(dll, temporary, overwrite: false);
                if (Hash(temporary) != expectedHash) throw new LoaderException(22, "Source DLL changed during copy.");
                VerifyLoad();
                File.Move(temporary, destination, overwrite: false);
            }
            finally
            {
                // Only this invocation's uniquely named temporary file is eligible for cleanup.
                if (SamePath(Path.GetDirectoryName(temporary)!, options.ClientDir) && File.Exists(temporary)) File.Delete(temporary);
            }
        }
        if (Hash(destination) != expectedHash) throw new LoaderException(22, "Destination DLL changed during verification.");
        VerifyLoad();
        Console.WriteLine("Insert 秒杀 / 单独反引号 ` 加速；等待加载成功。");
        WindowLoadResult windowResult = WindowLoad(target, destination, image, VerifyLoad);
        VerifyLoad();
        uint result = windowResult.InstallCode;
        Console.WriteLine($"InstallCompanion100=0x{result:X8}");
        uint companion = windowResult.CompanionStatus;
        uint quick = windowResult.QuickStatus;
        Console.WriteLine($"CompanionStatus100=0x{companion:X8}; QuickTestStatus100=0x{quick:X8}");
        VerifyInstalledResult(windowResult);
        Console.WriteLine("插件已加载。窗口回调状态已确认：安装成功，Insert 关闭、反引号 ` 加速关闭。");
        Console.WriteLine($"LOAD_OK PID={target.Pid} CREATED_FILETIME={target.Created} INSTALLED=1 QUICK=0x{quick:X8} DLL={destination}");
        string nativeLog = Path.Combine(Path.GetDirectoryName(destination)!, $"quicktest100-{target.Pid}.log");
        Console.WriteLine($"原生日志：{nativeLog}");
        if (options.NoFollow)
        {
            Console.WriteLine("安装成功，已按 --no-follow 结束加载器。插件继续在该游戏进程中运行。");
            return 0;
        }
        Console.WriteLine("下面显示本 PID 的中文日志。Ctrl+C 仅停止观察；插件继续加载，可按 Insert/反引号 ` 关闭或退出游戏。");
        FollowTail(target, nativeLog);
        return 0;
    }

    private static void VerifyInstalledResult(WindowLoadResult result)
    {
        if (result.InstallCode != 1 || result.CompanionStatus != 1 || result.QuickStatus != 1 || result.Error != 0)
            throw new LoaderException(31, "原生插件未确认安装成功且两个开关默认关闭，拒绝报告加载成功。请查看窗口回调返回码；退出游戏后再重新加载。");
    }

    private static void RejectLoadedPlugin(IEnumerable<Module> modules, string dll)
    {
        Module? existing = modules.FirstOrDefault(m =>
            Path.GetFileName(m.Path).Equals(DllName, StringComparison.OrdinalIgnoreCase) || SamePath(m.Path, dll));
        if (existing is not null)
            throw new LoaderException(21, $"插件已在该游戏进程中加载，拒绝重复安装。已加载路径：{existing.Path}。更新时请退出游戏后重新加载。");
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
                            if (partial.Length > 65536) { Console.WriteLine("[日志] 单行过长，跳过未完成行。"); partial = ""; }
                        }
                        warned = false;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (!warned) Console.Error.WriteLine($"[日志] 暂时无法读取本 PID 日志：{e.Message}");
                    warned = true;
                }
                Thread.Sleep(250);
            }
            Console.WriteLine(Volatile.Read(ref stop) != 0
                ? "已停止日志观察；插件仍在游戏中运行，可按 Insert/反引号 ` 关闭或退出游戏。"
                : "游戏进程已退出，日志观察结束。");
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static Module LoadModule(Target target, string path, string exe)
    {
        RemoteLoadResult result = RemoteLoadLibrary(target, path, () => target.Verify(exe));
        Console.WriteLine($"LoadLibraryExW(flags=0x{RemoteLoadFlags:X8}): HMODULE=0x{result.Module.ToInt64():X16}; thread=0x{result.ThreadExitCode:X8}; Win32={result.Error}");
        if (result.Module == 0)
            throw new LoaderException(26, $"加载 DLL 失败：Win32 错误 {result.Error}（{new Win32Exception(unchecked((int)result.Error)).Message}）。路径：{path}");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            target.Verify(exe);
            List<Module> modules = target.Modules();
            Module? module = modules.SingleOrDefault(m => m.Base == result.Module);
            if (module is not null)
            {
                if (!SamePath(module.Path, path))
                    throw new LoaderException(26, $"DLL 模块句柄与路径不一致：HMODULE=0x{result.Module.ToInt64():X16}，实际路径：{module.Path}，预期路径：{path}");
                return module;
            }
            if (modules.Any(m => SamePath(m.Path, path)))
                throw new LoaderException(26, "DLL 路径存在，但模块基址与 LoadLibraryExW 返回的完整句柄不一致。");
            Thread.Sleep(50);
        }
        throw new LoaderException(26, $"LoadLibraryExW 返回成功，但模块列表未发现对应句柄和路径：HMODULE=0x{result.Module.ToInt64():X16}，路径：{path}");
    }

    private const uint RemoteLoadFlags = 0x900; // DLL_LOAD_DIR | SYSTEM32; the file handle is NULL.
    private const uint RemoteLoadComplete = 0x51544C44;
    private const int RemoteLoadHeaderSize = 48;
    private sealed record RemoteLoadResult(nint Module, uint Error, uint ThreadExitCode);

    // Windows x64: preserve RBX; keep a 16-byte aligned stack and 32-byte shadow space.
    // Input: RCX -> {LoadLibraryExW, GetLastError, path, HMODULE, error, flags, complete}.
    private static readonly byte[] RemoteLoadCode = [
        0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x89, 0xCB,
        0x48, 0x8B, 0x4B, 0x10, 0x31, 0xD2, 0x44, 0x8B, 0x43, 0x24,
        0xFF, 0x13, 0x48, 0x89, 0x43, 0x18, 0x48, 0x85, 0xC0, 0x75, 0x08,
        0xFF, 0x53, 0x08, 0x89, 0x43, 0x20, 0xEB, 0x05,
        0x31, 0xC0, 0x89, 0x43, 0x20, 0xB8, 0x44, 0x4C, 0x54, 0x51,
        0x89, 0x43, 0x28, 0x48, 0x83, 0xC4, 0x20, 0x5B, 0xC3
    ];

    private static RemoteLoadResult RemoteLoadLibrary(Target target, string path, Action verify)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || !Path.IsPathFullyQualified(path) || path.Contains('\0'))
            throw new LoaderException(25, "远程加载要求 Windows x64 和不含空字符的绝对 DLL 路径。");
        path = Path.GetFullPath(path);
        nint load = ResolveRemoteSystemApi(target, "LoadLibraryExW");
        nint getError = ResolveRemoteSystemApi(target, "GetLastError");
        byte[] text = Encoding.Unicode.GetBytes(path + '\0');
        byte[] data = new byte[checked(RemoteLoadHeaderSize + text.Length)];
        nint remoteData = 0, remoteCode = 0;
        bool canRelease = true;
        verify();
        try
        {
            remoteData = Native.VirtualAllocEx(target.Handle, 0, (nuint)data.Length, 0x3000, 0x04);
            if (remoteData == 0) Native.Fail("VirtualAllocEx (load data)");
            remoteCode = Native.VirtualAllocEx(target.Handle, 0, (nuint)RemoteLoadCode.Length, 0x3000, 0x04);
            if (remoteCode == 0) Native.Fail("VirtualAllocEx (load code)");
            nint remotePath = Add(remoteData, RemoteLoadHeaderSize);
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(0, 8), load.ToInt64());
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8, 8), getError.ToInt64());
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16, 8), remotePath.ToInt64());
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36, 4), RemoteLoadFlags);
            text.CopyTo(data, RemoteLoadHeaderSize);
            WriteRemote(target, remoteData, data);
            WriteRemote(target, remoteCode, RemoteLoadCode);
            if (!Native.VirtualProtectEx(target.Handle, remoteCode, (nuint)RemoteLoadCode.Length, 0x20, out _))
                Native.Fail("VirtualProtectEx (load code RW to RX)");
            if (!Native.FlushInstructionCache(target.Handle, remoteCode, (nuint)RemoteLoadCode.Length))
                Native.Fail("FlushInstructionCache (load code)");
            verify();
            uint exit = Call(target, remoteCode, remoteData, "LoadLibraryExW", () => canRelease = false);
            verify();
            if (exit != RemoteLoadComplete)
                throw new LoaderException(26, $"远程加载线程异常返回：0x{exit:X8}；未得到有效加载结果。");
            byte[] result = new byte[RemoteLoadHeaderSize];
            if (!Native.ReadProcessMemory(target.Handle, remoteData, result, (nuint)result.Length, out nuint read) || read != (nuint)result.Length)
                Native.Fail("ReadProcessMemory (load result)");
            if (!result.AsSpan(0, 24).SequenceEqual(data.AsSpan(0, 24)) ||
                BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(36, 4)) != RemoteLoadFlags ||
                BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(40, 4)) != RemoteLoadComplete)
                throw new LoaderException(26, "远程加载参数或完成标记不一致，拒绝使用结果。");
            long module = BinaryPrimitives.ReadInt64LittleEndian(result.AsSpan(24, 8));
            if (module < 0) throw new LoaderException(26, "远程加载返回了无效模块句柄。");
            return new((nint)module, BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(32, 4)), exit);
        }
        finally
        {
            // A timed-out or unobservable thread may still use BOTH allocations.
            // Leave them intact and never terminate the thread.
            if (canRelease)
            {
                FreeRemote(target, remoteCode);
                FreeRemote(target, remoteData);
            }
        }
    }

    private static void WriteRemote(Target target, nint address, byte[] bytes)
    {
        if (!Native.WriteProcessMemory(target.Handle, address, bytes, (nuint)bytes.Length, out nuint written) || written != (nuint)bytes.Length)
            Native.Fail("WriteProcessMemory (load stub)");
    }

    private static void FreeRemote(Target target, nint address)
    {
        if (address != 0 && !Native.VirtualFreeEx(target.Handle, address, 0, 0x8000))
            Console.Error.WriteLine($"Cleanup warning: VirtualFreeEx failed ({Marshal.GetLastWin32Error()}).");
    }

    private static nint ResolveRemoteSystemApi(Target target, string name)
    {
        nint kernel = Native.GetModuleHandleW("kernel32.dll");
        nint address = Native.GetProcAddress(kernel, name);
        nint backing = 0;
        if (address == 0 || !Native.GetModuleHandleExW(6, address, out backing)) Native.Fail($"Resolve {name}");
        var filename = new StringBuilder(32768);
        uint length = Native.GetModuleFileNameW(backing, filename, (uint)filename.Capacity);
        if (length == 0 || length >= filename.Capacity) Native.Fail("GetModuleFileNameW");
        string backingPath = filename.ToString();
        string basename = Path.GetFileName(backingPath);
        if ((!basename.Equals("kernelbase.dll", StringComparison.OrdinalIgnoreCase) &&
             !basename.Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase) &&
             !basename.Equals("ntdll.dll", StringComparison.OrdinalIgnoreCase)) ||
            !SamePath(Path.GetDirectoryName(backingPath)!, Environment.SystemDirectory))
            throw new LoaderException(25, $"{name} does not resolve inside a trusted System32 module.");
        Module targetBacking = target.Modules().SingleOrDefault(m => SamePath(m.Path, backingPath))
            ?? throw new LoaderException(25, $"Cannot locate the exact {name} backing module in the target.");
        long rva = checked(address.ToInt64() - backing.ToInt64());
        if (rva < 0 || (ulong)rva >= targetBacking.Size) throw new LoaderException(25, $"{name} RVA is outside its target module.");
        nint remote = Add(targetBacking.Base, (uint)rva);
        nuint size = (nuint)Marshal.SizeOf<Native.MemoryInfo>();
        if (Native.VirtualQueryEx(target.Handle, remote, out Native.MemoryInfo info, size) != size)
            Native.Fail($"VirtualQueryEx ({name})");
        uint protection = info.Protect & 0xFF;
        if (info.AllocationBase != targetBacking.Base || info.State != 0x1000 || info.Type != 0x1000000 ||
            (info.Protect & 0x100) != 0 || (protection != 0x10 && protection != 0x20 && protection != 0x40 && protection != 0x80))
            throw new LoaderException(25, $"{name} target address is not executable memory in the expected system image.");
        return remote;
    }

    private static nint Add(nint address, uint rva) => checked((nint)(address.ToInt64() + rva));

    private static uint Call(Target target, nint function, nint parameter, string operation, Action? timeout = null)
    {
        using SafeKernelHandle thread = Native.CreateRemoteThread(target.Handle, 0, 0, function, parameter, 0, out _);
        if (thread.IsInvalid) Native.Fail($"CreateRemoteThread ({operation})");
        uint wait = Native.WaitForSingleObject(thread, 10000);
        if (wait != 0)
        {
            timeout?.Invoke();
            throw new LoaderException(30, $"{operation} did not complete within the bounded wait (0x{wait:X8}). The thread was not terminated. Restart the game before trying again.");
        }
        if (!Native.GetExitCodeThread(thread, out uint result)) Native.Fail($"GetExitCodeThread ({operation})");
        return result;
    }

    private sealed record Options(string ClientDir, string? Dll, bool VerifyOnly, bool SelfTest, bool Help,
        uint? Pid, long? CreatedFileTime, bool NoFollow, bool InPlace)
    {
        public static Options Parse(string[] args)
        {
            string client = AppContext.BaseDirectory;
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
                            throw new LoaderException(2, "--created-filetime requires a positive decimal Windows creation FILETIME.");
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

        public static Target OpenExact(uint pid, long created, string exe) => OpenExact(pid, created, t => t.Verify(exe));

        // The verifier overload is used only by the isolated loader self-test; normal loading always pins ClientHash.
        public static Target OpenExact(uint pid, long created, Action<Target> verify)
        {
            if (pid == 0 || created <= 0) throw new LoaderException(2, "Exact process identity requires a nonzero PID and positive creation FILETIME.");
            SafeKernelHandle handle = Native.OpenProcess(0x0010 | 0x0400 | 0x1000 | 0x100000, false, pid);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new LoaderException(20, $"无法打开明确指定的 PID={pid}（Win32 {error}）；不会搜索或加载其他游戏进程。");
            }
            var target = new Target(pid, created, handle);
            try { verify(target); return target; }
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
                    if (query.IsInvalid) throw new LoaderException(20, "A DNF process cannot be inspected. Run the loader with the same privileges as the game.");
                    string path = QueryPath(query);
                    if (SamePath(path, exe)) matches.Add(((uint)process.Id, Creation(query)));
                }
            }
            if (matches.Count != 1) throw new LoaderException(20, $"Expected exactly one running DNF.exe at the selected client path; found {matches.Count}.");
            var match = matches[0];
            SafeKernelHandle handle = Native.OpenProcess(0x0010 | 0x0400 | 0x1000 | 0x100000, false, match.Pid);
            if (handle.IsInvalid) { handle.Dispose(); Native.Fail("OpenProcess"); }
            var target = new Target(match.Pid, match.Created, handle);
            try { target.Verify(exe); return target; }
            catch { target.Dispose(); throw; }
        }

        public void Verify(string exe) => VerifyImage(exe, ClientHash);

        public void VerifyImage(string exe, string expectedHash)
        {
            if (Native.WaitForSingleObject(Handle, 0) != 0x102 || Creation(Handle) != Created || !SamePath(QueryPath(Handle), exe))
                throw new LoaderException(27, "The selected process exited or changed identity; no further action was performed.");
            VerifyClientFile(exe, expectedHash: expectedHash);
            if (Native.WaitForSingleObject(Handle, 0) != 0x102 || Creation(Handle) != Created)
                throw new LoaderException(27, "The selected process exited during executable verification.");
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
            if (snapshot is null || snapshot.IsInvalid) throw new LoaderException(28, "Module snapshot remained unavailable after bounded retries.");
            using (snapshot)
            {
                var modules = new List<Module>();
                var entry = new Native.ModuleEntry { Size = (uint)Marshal.SizeOf<Native.ModuleEntry>() };
                if (!Native.Module32FirstW(snapshot, ref entry)) Native.Fail("Module32FirstW");
                do
                {
                    if (entry.ProcessId != Pid || entry.ExePath.Length == 0 || entry.ExePath.Length >= 259)
                        throw new LoaderException(28, "Module snapshot path is missing or may be truncated.");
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
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)] public static extern nint GetProcAddress(nint module, string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetModuleHandleExW(uint flags, nint address, out nint module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern uint GetModuleFileNameW(nint module, StringBuilder name, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern nint VirtualAllocEx(SafeKernelHandle process, nint address, nuint size, uint allocation, uint protection);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool VirtualFreeEx(SafeKernelHandle process, nint address, nuint size, uint freeType);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool WriteProcessMemory(SafeKernelHandle process, nint address, byte[] buffer, nuint size, out nuint written);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ReadProcessMemory(SafeKernelHandle process, nint address, [Out] byte[] buffer, nuint size, out nuint read);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool VirtualProtectEx(SafeKernelHandle process, nint address, nuint size, uint protection, out uint previous);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FlushInstructionCache(SafeKernelHandle process, nint address, nuint size);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern nuint VirtualQueryEx(SafeKernelHandle process, nint address, out MemoryInfo info, nuint size);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FreeLibrary(nint module);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeKernelHandle CreateRemoteThread(SafeKernelHandle process, nint attributes, nuint stack, nint start, nint parameter, uint flags, out uint id);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetExitCodeThread(SafeKernelHandle thread, out uint result);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool CloseHandle(nint handle);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeKernelHandle CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool Module32FirstW(SafeKernelHandle snapshot, ref ModuleEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool Module32NextW(SafeKernelHandle snapshot, ref ModuleEntry entry);
        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryInfo
        {
            public nint Base, AllocationBase;
            public uint AllocationProtect;
            public nuint RegionSize;
            public uint State, Protect, Type;
        }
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
                    if (!sections.Any(s => (s.Flags & 0x20000000) != 0 && rva >= s.Rva && (ulong)rva < (ulong)s.Rva + s.RawSize)) Bad("required export is not executable file-backed code");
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
            if (good.SizeOfImage != 0x2000 || good.Export("InstallCompanion100") != 0x1500) throw new InvalidDataException("Valid vector failed.");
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
            Console.WriteLine($"SELF_TEST: {passed} pure PE checks passed; no process access or file writes.");
            return 0;
        }
    }
}
