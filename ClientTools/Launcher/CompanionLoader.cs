using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Native;

internal static partial class Program
{
    // Load only the repository's x64 helper into the already pinned, owned
    // client. The helper chains the current codec and validates native sites.
    static void InstallCompanionReader(Target target)
    {
        // Prefer a copy next to the pinned client.  The 100 client keeps the
        // same native loader policy as the historical 90CN helper and may
        // reject a remote LoadLibraryW path outside its own directory.  Keep
        // the repository and runtime copies as fallbacks for development and
        // packaged installs that do not materialize the client-side copy.
        string[] candidates = [Path.Combine(Client, "DNF100Companion.dll"),
            Path.Combine(Project, "runtime", "bin", "DNF100Companion.dll"),
            Path.Combine(Project, "Patch", "CompanionProjection100", "DNF100Companion.dll")];
        string? library = candidates.FirstOrDefault(File.Exists);
        if (library == null) { target.CompanionChecked = true; Log("COMPANION_READER_ABSENT: native companion projection unavailable"); return; }
        // Include every signature checked by profile100_matches. Any still-packed
        // site becoming ready must release a previous 0x109 attempt.
        int[] readinessSites = [0x49395B0,0x3CD0A70,0x3E614B0,0x3CCE360,0x3CCE7E0,0x506A410,
            0x3CE4EA0,0x4FAF960,0x5070C50,0x3E6D9F0,0x33795F0,0x3A4BED0,0x3F7C580,0x3A329D0,
            0x374F240,0x374DA70,0x5079EC0,0x5079F00,0x5079F10,0x5078CC0,0x3CE3E60,0x3F883E0,
            0x3F91BA0,0x3F6FB10,0x3F7A470,0x3F767C0,0x3E75CC0,0x3E71EE0,0x3E6A4E0,0x5826EC0,
            0x3D9DDD0,0x3F823D0,0x3CD0520,0x3D4FEE0,0x3EEEB6B,0x52360E0,0x3EF1DE0,0x5C8C320,
            0x3CB4D02,0x30D6C20,0x46A9050,0x46A7ED0,0x3CD8160,0x3CD03BD,0x3EF1CE2,0x3EF1D0A,
            0x471FDE0];
        byte[] readiness = readinessSites.SelectMany(rva => Read(target.Handle,target.Base+rva,16) ?? new byte[16]).ToArray();
        string readinessHash = Convert.ToHexString(SHA256.HashData(readiness));
        if (target.CompanionReadiness == readinessHash) return;
        target.CompanionReadiness = readinessHash;
        library = Path.GetFullPath(library);
        byte[] binary = File.ReadAllBytes(library);
        if (binary.Length < 0x100 || BitConverter.ToUInt16(binary, 0) != 0x5A4D)
            throw new InvalidDataException("支援兵 DLL 不是有效 PE 文件。");
        int pe = BitConverter.ToInt32(binary, 0x3C);
        if (pe < 0 || pe > binary.Length - 26 || BitConverter.ToUInt32(binary, pe) != 0x4550
            || BitConverter.ToUInt16(binary, pe + 4) != 0x8664 || BitConverter.ToUInt16(binary, pe + 24) != 0x20B)
            throw new InvalidDataException("支援兵 DLL 必须是 100 客户端的 x64/PE32+ 版本。");
        nint local = CompanionNative.LoadLibraryEx(library, 0, 1); // DONT_RESOLVE_DLL_REFERENCES
        if (local == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Load companion export table");
        long installOffset;
        try
        {
            nint install = GetProcAddress(local, "InstallCompanion100");
            if (install == 0) throw new InvalidDataException("支援兵 DLL 缺少 InstallCompanion100 导出。");
            installOffset = install.ToInt64() - local.ToInt64();
        }
        finally { CompanionNative.FreeLibrary(local); }
        byte[] path = Encoding.Unicode.GetBytes(library + "\0");
        nint storage = VirtualAllocEx(target.Handle, 0, (nuint)path.Length, 0x3000, 0x04);
        if (storage == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate companion path");
        bool loadFinished = false;
        try
        {
            Write(target.Handle, storage.ToInt64(), path);
            nint loader = GetProcAddress(GetModuleHandle("kernel32.dll"), "LoadLibraryW");
            if (loader == 0 || !CompanionNative.GetModuleHandleEx(6, loader, out nint loaderModule))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Resolve native DLL loader");
            var modulePath = new StringBuilder(32768);
            if (CompanionNative.GetModuleFileName(loaderModule, modulePath, modulePath.Capacity) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Resolve native DLL loader module");
            target.Process.Refresh();
            string moduleName = Path.GetFileName(modulePath.ToString());
            var remoteLoaderModule = target.Process.Modules.Cast<ProcessModule>().Single(m => m.ModuleName.Equals(moduleName, StringComparison.OrdinalIgnoreCase));
            long remoteLoader = remoteLoaderModule.BaseAddress.ToInt64() + loader.ToInt64() - loaderModule.ToInt64();
            uint loadResult = RunCompanionThread(target, remoteLoader, storage.ToInt64(), "LoadLibraryW");
            Log($"COMPANION_LOADLIBRARY_RETURN value=0x{loadResult:X8} path={library}");
            if (loadResult == 0)
                throw new InvalidOperationException("客户端无法加载支援兵 DLL；LoadLibraryW 返回 0。请检查客户端进程权限和 DLL 路径。" );
            loadFinished = true;
        }
        finally
        {
            // On timeout the remote thread can still read this allocation.
            if (loadFinished) CompanionNative.VirtualFreeEx(target.Handle, storage, 0, 0x8000);
        }
        ProcessModule? remoteLibrary = null;
        for (int attempt = 0; attempt < 20 && remoteLibrary == null; attempt++)
        {
            target.Process.Refresh();
            try
            {
                remoteLibrary = target.Process.Modules.Cast<ProcessModule>().FirstOrDefault(m => SameModule(m.FileName, library));
                if (remoteLibrary == null && attempt == 0)
                    Log("COMPANION_MODULE_WAIT modules=" + string.Join(",", target.Process.Modules.Cast<ProcessModule>().Select(m => Path.GetFileName(m.FileName)).Take(32)));
            }
            catch (Exception error)
            {
                Log("COMPANION_MODULE_ENUM_FAILED " + error.Message);
            }
            if (remoteLibrary == null) Thread.Sleep(50);
        }
        if (remoteLibrary == null)
            throw new InvalidOperationException("客户端支援兵 DLL 模块没有出现。请查看 launcher 日志中的 COMPANION_LOADLIBRARY_RETURN 和 COMPANION_MODULE_WAIT。" );
        uint status = RunCompanionThread(target, remoteLibrary.BaseAddress.ToInt64() + installOffset, target.Base, "InstallCompanion100");
        string report = Path.Combine(Project, "runtime", "client-companion.json");
        File.WriteAllText(report, JsonSerializer.Serialize(new { pid = target.Process.Id, clientHash = "C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B",
            helperPath = library, helperHash = Convert.ToHexString(SHA256.HashData(binary)), status, installed = status == 1,
            processStartedTicks = target.Process.StartTime.ToUniversalTime().Ticks,
            gameplayVerified = false, installTick = Environment.TickCount64, observedAt = DateTimeOffset.UtcNow }));
        if (status == 0x109) { Log("COMPANION_READER_WAIT: native signatures not ready; retry only after runtime code changes"); return; }
        if (status != 1) throw new InvalidOperationException("支援兵原生入口校验或安装失败，状态：" + status);
        target.CompanionChecked = true;
        Log($"COMPANION_READER_INSTALLED PID={target.Process.Id}; native x64 hooks installed; gameplay acceptance remains separate");
    }

    static bool SameModule(string candidate, string expected)
    {
        string left = Path.GetFullPath(candidate).TrimEnd('\\');
        string right = Path.GetFullPath(expected).TrimEnd('\\');
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(left), Path.GetFileName(right), StringComparison.OrdinalIgnoreCase);
    }

    static uint RunCompanionThread(Target target, long entry, long argument, string operation)
    {
        nint thread = CompanionNative.CreateRemoteThread(target.Handle, 0, 0, (nint)entry, (nint)argument, 0, out _);
        if (thread == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
        try
        {
            uint wait = CompanionNative.WaitForSingleObject(thread, 10000);
            if (wait != 0) throw new InvalidOperationException($"支援兵初始化 {operation} 未完成，wait={wait}。");
            if (!CompanionNative.GetExitCodeThread(thread, out uint status)) throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
            return status;
        }
        finally { CloseHandle(thread); }
    }
}

internal static class CompanionNative
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint LoadLibraryEx(string file, nint fileHandle, uint flags);
    [DllImport("kernel32.dll")] internal static extern bool FreeLibrary(nint module);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool GetModuleHandleEx(uint flags, nint address, out nint module);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern uint GetModuleFileName(nint module, StringBuilder path, int capacity);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern nint CreateRemoteThread(nint process, nint attributes, nuint stackSize, nint start, nint parameter, uint flags, out uint threadId);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetExitCodeThread(nint handle, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool VirtualFreeEx(nint process, nint address, nuint size, uint type);
}
