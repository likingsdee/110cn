using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static partial class Program
{
    private const string WindowInstallMessage = "DNF100QuickTest.Install.v2";
    private sealed record WindowLoadResult(uint InstallCode, uint CompanionStatus, uint QuickStatus, uint Error, nint Module);

    private static WindowLoadResult WindowLoad(Target target, string dll, PeImage image, Action verify)
    {
        verify();
        using Process process = Process.GetProcessById(checked((int)target.Pid));
        nint window = process.MainWindowHandle;
        if (window == 0 || !WindowNative.IsWindowVisible(window) || WindowNative.GetWindow(window, 4) != 0)
            throw new LoaderException(32, "未找到该游戏进程的可见主窗口。进入城镇并保留游戏窗口后再加载。");
        return WindowLoadCore(target, dll, image, window, verify, requireVisible: true);
    }

    private static WindowLoadResult WindowLoadCore(Target target, string dll, PeImage image, nint window, Action verify, bool requireVisible)
    {
        if (target.Pid == 0 || !Path.IsPathFullyQualified(dll) || dll.Contains('\0'))
            throw new LoaderException(32, "窗口加载要求明确的目标 PID 和绝对 DLL 路径。");
        uint export = image.Export(WindowHookExport);
        uint message = WindowNative.RegisterWindowMessageW(WindowInstallMessage);
        if (message == 0) Native.Fail("RegisterWindowMessageW");
        uint thread = WindowNative.GetWindowThreadProcessId(window, out uint owner);
        if (thread == 0 || owner != target.Pid || !WindowNative.IsWindow(window) ||
            (requireVisible && !WindowNative.IsWindowVisible(window)))
            throw new LoaderException(32, "选定窗口的进程或线程身份不匹配，未注册消息 hook。");
        string resultPath;
        uint nonce;
        do
        {
            nonce = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            resultPath = Path.Combine(Path.GetDirectoryName(dll)!, $"quicktest-windowload-{target.Pid}-{nonce}.bin");
        } while (File.Exists(resultPath) || Directory.Exists(resultPath));
        verify();
        if (Hash(dll) != image.FileHash) throw new LoaderException(22, "窗口加载前 DLL 文件已变化。");
        nint local = 0, hook = 0;
        try
        {
            local = WindowNative.LoadLibraryExW(dll, 0, RemoteLoadFlags);
            if (local == 0)
            {
                int error = Marshal.GetLastWin32Error();
                throw new LoaderException(32, $"本地加载 hook DLL 失败：Win32 错误 {error}（{new Win32Exception(error).Message}）。");
            }
            var localPath = new StringBuilder(32768);
            uint length = Native.GetModuleFileNameW(local, localPath, (uint)localPath.Capacity);
            nint callback = Native.GetProcAddress(local, WindowHookExport);
            if (length == 0 || length >= localPath.Capacity || !SamePath(localPath.ToString(), dll) ||
                callback == 0 || callback.ToInt64() - local.ToInt64() != export || Hash(dll) != image.FileHash)
                throw new LoaderException(32, "本地 hook DLL 的路径、hash 或导出地址与静态验证不一致。");
            verify();
            RejectLoadedPlugin(target.Modules(), dll);
            if (WindowNative.GetWindowThreadProcessId(window, out owner) != thread || owner != target.Pid ||
                (requireVisible && !WindowNative.IsWindowVisible(window)))
                throw new LoaderException(32, "窗口身份发生变化，未注册消息 hook。");
            EnsureWindowResultAbsent(resultPath);
            hook = WindowNative.SetWindowsHookExW(3, callback, local, thread); // WH_GETMESSAGE; never a global hook.
            if (hook == 0)
            {
                int error = Marshal.GetLastWin32Error();
                throw new LoaderException(32, $"注册指定窗口线程的消息 hook 失败：Win32 错误 {error}（{new Win32Exception(error).Message}）。");
            }
            verify();
            EnsureWindowResultAbsent(resultPath);
            Console.WriteLine($"窗口消息加载：PID={target.Pid}，线程={thread}，HWND=0x{window.ToInt64():X}，nonce={nonce}，消息=0x{message:X}。");
            Console.WriteLine($"本次结果文件：{resultPath}");
            if (!WindowNative.PostMessageW(window, message, (nuint)target.Pid, (nint)nonce))
            {
                int error = Marshal.GetLastWin32Error();
                throw new LoaderException(32, $"投递窗口安装消息失败：Win32 错误 {error}（{new Win32Exception(error).Message}）。");
            }
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 10000)
            {
                verify();
                byte[]? bytes = ReadWindowResult(resultPath);
                if (bytes is not null)
                {
                    WindowLoadResult result = ParseWindowResult(bytes, target.Pid, nonce);
                    if (Hash(dll) != image.FileHash) throw new LoaderException(22, "窗口加载期间 DLL 文件已变化。");
                    Module? module = target.Modules().SingleOrDefault(m => m.Base == result.Module);
                    if (module is null || !SamePath(module.Path, dll) || module.Size != image.SizeOfImage)
                        throw new LoaderException(23, "窗口回调返回的模块基址、精确路径或映像大小与已验证 DLL 不一致。");
                    verify();
                    Console.WriteLine($"窗口回调：HMODULE=0x{result.Module.ToInt64():X16}，install=0x{result.InstallCode:X8}，companion=0x{result.CompanionStatus:X8}，quick=0x{result.QuickStatus:X8}，Win32={result.Error}。");
                    if (result.Error != 0)
                        throw new LoaderException(32, $"窗口回调失败：Win32 错误 {result.Error}（{new Win32Exception(unchecked((int)result.Error)).Message}）。");
                    return result;
                }
                Thread.Sleep(25);
            }
            throw new LoaderException(32, "指定窗口线程在 10 秒内未产生本次有效加载结果。插件可能已由窗口线程载入；请退出游戏后再试，避免重复加载。");
        }
        finally
        {
            if (hook != 0 && !WindowNative.UnhookWindowsHookEx(hook))
                Console.Error.WriteLine($"取消本次消息 hook 失败：Win32 {Marshal.GetLastWin32Error()}。");
            if (local != 0 && !WindowNative.FreeLibrary(local))
                Console.Error.WriteLine($"释放本地 hook DLL 引用失败：Win32 {Marshal.GetLastWin32Error()}。");
        }
    }

    private static void EnsureWindowResultAbsent(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new LoaderException(32, "本次随机 PID/nonce 结果路径已存在，拒绝使用旧结果或发送安装请求。");
    }

    private static byte[]? ReadWindowResult(string path)
    {
        // Filesystem creation times can be coarser than UtcNow, or retain old values after deletion/recreation.
        // Freshness comes from the absent random PID/nonce path, native CREATE_NEW, and exact result PID/nonce,
        // followed by the target process and module/path/hash checks; timestamps add no independent guarantee.
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != 40) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != 40) return null;
            byte[] bytes = new byte[40];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (IOException) { return null; } // The callback may still be writing; read only after its handle closes.
    }

    private static WindowLoadResult ParseWindowResult(byte[] bytes, uint pid, uint nonce)
    {
        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
        if (bytes.Length != 40 || U32(0) != 0x32544851 || U32(4) != 2 || U32(8) != pid || U32(12) != nonce)
            throw new LoaderException(32, "窗口加载结果的长度、协议版本、PID 或 nonce 不匹配。");
        ulong module = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(32, 8));
        if (module == 0 || module > long.MaxValue) throw new LoaderException(32, "窗口加载结果包含无效模块基址。");
        return new(U32(16), U32(20), U32(24), U32(28), (nint)(long)module);
    }

    private static class WindowNative
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint LoadLibraryExW(string file, nint reserved, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FreeLibrary(nint module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint GetModuleHandleW(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern uint RegisterWindowMessageW(string name);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint GetWindowThreadProcessId(nint window, out uint pid);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] public static extern nint GetWindow(nint window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint SetWindowsHookExW(int id, nint callback, nint module, uint thread);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool UnhookWindowsHookEx(nint hook);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool PostMessageW(nint window, uint message, nuint wparam, nint lparam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WindowClass value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint CreateWindowExW(uint extended, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint DefWindowProcW(nint window, uint message, nuint wparam, nint lparam);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DestroyWindow(nint window);
        [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetMessageW(out WindowMessage message, nint window, uint first, uint last);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool TranslateMessage(ref WindowMessage message);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint DispatchMessageW(ref WindowMessage message);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate nint WindowProc(nint window, uint message, nuint wparam, nint lparam);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct WindowClass
        {
            public uint Size, Style;
            public nint Procedure;
            public int ClassExtra, WindowExtra;
            public nint Instance, Icon, Cursor, Background;
            [MarshalAs(UnmanagedType.LPWStr)] public string? Menu;
            [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
            public nint SmallIcon;
        }
        [StructLayout(LayoutKind.Sequential)] public struct WindowMessage
        {
            public nint Window;
            public uint Message;
            public nuint WParam;
            public nint LParam;
            public uint Time;
            public int X, Y;
            public uint Private;
        }
    }
}
