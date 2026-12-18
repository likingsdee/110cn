using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: SupportedOSPlatform("windows")]

internal sealed class NativeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public NativeHandle() : base(true) { }
    protected override bool ReleaseHandle() => Native.CloseHandle(handle);
}

internal static class Native
{
    internal const uint Query = 0x1000;
    internal const uint PatchAccess = Query | 0x0400 | 0x0800 | 0x0020 | 0x0010 | 0x0008 | 0x0001;
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint Low, High;
        public readonly long Value => unchecked((long)((ulong)High << 32 | Low));
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ModuleEntry
    {
        public uint Size, Id, Pid, GlobalUsage, Usage;
        public nint Base;
        public uint BaseSize;
        public nint Module;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("kernel32.dll", SetLastError = true)] internal static extern NativeHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern NativeHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Process32First(NativeHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Process32Next(NativeHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Module32FirstW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Module32First(NativeHandle snapshot, ref ModuleEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Module32NextW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Module32Next(NativeHandle snapshot, ref ModuleEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint GetProcessId(NativeHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetProcessTimes(NativeHandle process, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool QueryFullProcessImageName(NativeHandle process, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern nint VirtualAllocEx(NativeHandle process, nint at, nuint size, uint type, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool VirtualFreeEx(NativeHandle process, nint at, nuint size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool VirtualProtectEx(NativeHandle process, nint at, nuint size, uint protection, out uint old);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ReadProcessMemory(NativeHandle process, nint at, byte[] buffer, nuint size, out nuint count);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool WriteProcessMemory(NativeHandle process, nint at, byte[] buffer, nuint size, out nuint count);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool FlushInstructionCache(NativeHandle process, nint at, nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CloseHandle(nint handle);
    [DllImport("ntdll.dll")] internal static extern int NtSuspendProcess(NativeHandle process);
    [DllImport("ntdll.dll")] internal static extern int NtResumeProcess(NativeHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TerminateProcess(NativeHandle process, uint exitCode);

    internal static Exception Error(string operation) => new Win32Exception(Marshal.GetLastWin32Error(), operation);
    internal static List<ProcessEntry> Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) throw Error("无法枚举进程祖先链");
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Name = "" };
        var entries = new List<ProcessEntry>();
        if (!Process32First(snapshot, ref entry))
        {
            if (Marshal.GetLastWin32Error() == 18) return entries;
            throw Error("无法读取进程快照");
        }
        do { entries.Add(entry); } while (Process32Next(snapshot, ref entry));
        if (Marshal.GetLastWin32Error() != 18) throw Error("进程快照未完整读取");
        return entries;
    }
    internal static (long Created, long Exited, string Image) Identity(NativeHandle handle)
        => ReadIdentity(() => Lifetime(handle), () => Image(handle));

    internal static (long Created, long Exited, string Image) ReadIdentity(
        Func<(int Pid, long Created, long Exited)> readLifetime, Func<string> readImage)
    {
        var before = readLifetime();
        (int Pid, long Created, long Exited) Recheck()
        {
            var after = readLifetime();
            if (after.Pid != before.Pid || after.Created != before.Created)
                throw new InvalidDataException("查询期间进程身份发生变化，拒绝使用路径。");
            return after;
        }
        // A candidate that has already exited cannot become a tracked ancestor.
        // In particular, do not query its potentially discarded image name.
        if (before.Exited != 0) return (before.Created, before.Exited, "");
        string image;
        try { image = readImage(); }
        catch (Win32Exception)
        {
            var ended = Recheck();
            if (ended.Exited != 0) return (ended.Created, ended.Exited, "");
            throw; // A live candidate's path failure is never authorization.
        }
        var final = Recheck();
        return (final.Created, final.Exited, image);
    }
    internal static (int Pid, long Created, long Exited) Lifetime(NativeHandle handle)
    {
        uint pid = GetProcessId(handle);
        if (pid == 0) throw Error("无法复核进程 PID");
        if (!GetProcessTimes(handle, out var created, out var exited, out _, out _)) throw Error("无法复核进程创建时间");
        return (checked((int)pid), created.Value, exited.Value);
    }
    internal static string Image(NativeHandle handle)
    {
        var path = new StringBuilder(32768);
        uint size = (uint)path.Capacity;
        if (!QueryFullProcessImageName(handle, 0, path, ref size))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"无法复核进程完整路径 PID={GetProcessId(handle)}");
        }
        return System.IO.Path.GetFullPath(path.ToString());
    }
    internal static long ModuleBase(int pid, string image)
    {
        using var snapshot = CreateToolhelp32Snapshot(8 | 16, (uint)pid);
        if (snapshot.IsInvalid) return 0; // The packed executable may not have a module list yet.
        var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>(), Name = "", Path = "" };
        if (!Module32First(snapshot, ref entry)) return 0;
        do
        {
            if (Program.SamePath(entry.Path, image)) return entry.Base.ToInt64();
        } while (Module32Next(snapshot, ref entry));
        return 0;
    }

    internal static ModuleEntry? FindModule(int pid, string name)
    {
        using var snapshot = CreateToolhelp32Snapshot(8 | 16, (uint)pid);
        if (snapshot.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 24 or 299) return null; // Packed image/module list not ready yet.
            throw new Win32Exception(error, "无法枚举已归属客户端的音乐组件");
        }
        var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>(), Name = "", Path = "" };
        if (!Module32First(snapshot, ref entry))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 18 or 24 or 299) return null;
            throw new Win32Exception(error, "无法读取客户端模块快照");
        }
        ModuleEntry? found = null;
        do
        {
            if (!string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (found is not null) throw new InvalidDataException("客户端加载了多个同名音乐组件，拒绝修改。");
            found = entry;
        } while (Module32Next(snapshot, ref entry));
        int ended = Marshal.GetLastWin32Error();
        if (ended != 18) throw new Win32Exception(ended, "客户端模块快照未完整读取");
        return found;
    }
}
