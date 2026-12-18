using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using static Native;

internal static partial class Program
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, uint family, uint tableClass, uint reserved);

    static long DirectSystemExport(Target target, string library, string export)
    {
        nint local = CompanionNative.LoadLibraryEx(library, 0, 0x800); // System32 only.
        if (local == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            nint entry = GetProcAddress(local, export);
            if (entry == 0 || !CompanionNative.GetModuleHandleEx(6, entry, out nint owner))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var path = new StringBuilder(32768);
            if (CompanionNative.GetModuleFileName(owner, path, path.Capacity) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            string identity = Path.GetFullPath(path.ToString());
            target.Process.Refresh();
            var remote = target.Process.Modules.Cast<ProcessModule>().Single(m =>
                string.Equals(Path.GetFullPath(m.FileName), identity, StringComparison.OrdinalIgnoreCase));
            long offset = entry.ToInt64() - owner.ToInt64();
            if (offset <= 0 || offset >= remote.ModuleMemorySize)
                throw new InvalidDataException("直连系统入口不属于匹配的模块。");
            return checked(remote.BaseAddress.ToInt64() + offset);
        }
        finally { CompanionNative.FreeLibrary(local); }
    }

    static bool HasOwnedDirectSocket(int processId, string remoteAddress, int[] ports)
    {
        int size = 0;
        uint result = GetExtendedTcpTable(0, ref size, false, 2, 5, 0);
        if (result != 122) throw new Win32Exception((int)result, "Read direct startup socket inventory");
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (size is < 4 or > 4 * 1024 * 1024) throw new InvalidDataException("启动连接清单长度异常。");
            int allocated = size;
            nint table = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(table, ref size, false, 2, 5, 0);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                uint rows = unchecked((uint)Marshal.ReadInt32(table));
                if (rows > (allocated - 4) / 24) throw new InvalidDataException("启动连接清单越界。");
                uint address = BitConverter.ToUInt32(IPAddress.Parse(remoteAddress).GetAddressBytes());
                for (int i = 0; i < rows; i++)
                {
                    nint row = table + 4 + i * 24;
                    int port = Marshal.ReadByte(row, 16) * 256 + Marshal.ReadByte(row, 17);
                    if (Marshal.ReadInt32(row, 20) == processId &&
                        unchecked((uint)Marshal.ReadInt32(row, 12)) == address && ports.Contains(port))
                        return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        throw new InvalidDataException("无法取得稳定的启动连接清单。");
    }

    static int DirectStartupSocketSelfTest()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (HasOwnedDirectSocket(Environment.ProcessId, "127.0.0.1", [port])) throw new Exception("Listener is not an outbound connection");
        using var client = new System.Net.Sockets.TcpClient();
        client.Connect(IPAddress.Loopback, port);
        using var server = listener.AcceptTcpClient();
        if (!HasOwnedDirectSocket(Environment.ProcessId, "127.0.0.1", [port]) ||
            HasOwnedDirectSocket(int.MaxValue, "127.0.0.1", [port]) ||
            HasOwnedDirectSocket(Environment.ProcessId, "203.0.113.1", [port]))
            throw new Exception("Direct startup TCP owner/address/network-order port detection");
        Console.WriteLine("PASS real TCP startup inventory: listener ignored, owner/address/port verified; no DNF started.");
        return 0;
    }

    // The process is suspended. Use the existing bounded, conservative stack
    // inspection contract; an in-flight core caller must never be adopted.
    static void EnsureDirectStartupIdle(Target target)
    {
        if (HasOwnedDirectSocket(target.Process.Id, CloudDirectAddress, DNF100.CloudLauncher.CloudDirectPorts.Current))
            throw new InvalidDataException("游戏已在直连组件就绪前建立连接，请重新启动。");
        foreach (ProcessThread thread in target.Process.Threads)
        using (thread)
        {
            nint handle = OpenThread(0x48, false, checked((uint)thread.Id));
            if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            nint allocation = Marshal.AllocHGlobal(0x4E0);
            try
            {
                bool active = OwnedThreadInspection.HasActiveFrame(
                    () => ReadOwnedThreadExitCode(handle, thread.Id), () =>
                    {
                        if (GetProcessIdOfThread(handle) != target.Process.Id)
                            throw new InvalidDataException("直连启动线程归属不匹配。");
                        nint context = (nint)((allocation.ToInt64() + 15) & ~15L);
                        Marshal.Copy(new byte[0x4D0], 0, context, 0x4D0);
                        Marshal.WriteInt32(context, 0x30, 0x100001);
                        if (!GetThreadContext(handle, context)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        long ip = Marshal.ReadInt64(context, 0xF8), sp = Marshal.ReadInt64(context, 0x98);
                        byte[] basic = new byte[48];
                        if (NtQueryInformationThread(handle, 0, basic, basic.Length, out int returned) != 0 || returned != basic.Length)
                            throw new InvalidDataException("无法核对直连启动线程栈。");
                        byte[] bounds = Read(target.Handle, checked(BitConverter.ToInt64(basic, 8) + 8), 16)
                            ?? throw new InvalidDataException("无法读取直连启动线程栈。");
                        int count = OwnedThreadInspection.StackByteCount(BitConverter.ToInt64(bounds, 8), BitConverter.ToInt64(bounds), sp);
                        byte[] stack = Read(target.Handle, sp, count) ?? throw new InvalidDataException("无法读取直连启动活动帧。");
                        return CloudDirectStartupGate.HasActiveFrame(target.Base, ip, stack);
                    }, error => ReportDeferredThreadSnapshot(target, thread.Id, error));
                if (active) throw new InvalidDataException("游戏连接流程已开始，无法安全安装直连组件，请重新启动。");
            }
            finally { Marshal.FreeHGlobal(allocation); CloseHandle(handle); }
        }
    }

    static bool TryInstallDirectStartupGates(Target target)
    {
        if (target.DirectGatePage != 0) return true;
        if (Clock.ElapsedMilliseconds < target.DirectImportsNextPoll) return false;
        long block = 0;
        int touched = 0;
        bool safe = true;
        Suspend(target);
        try
        {
            foreach (var site in CloudDirectCallsites.Sites)
                if (Read(target.Handle, target.Base + site.Rva, 6)?.SequenceEqual(CloudDirectCallsites.Original(site)) != true)
                {
                    target.DirectImportsNextPoll = Clock.ElapsedMilliseconds + 25;
                    if (target.Seen.Add("CLOUD_DIRECT_CALLS_PENDING"))
                        Log($"CLOUD_DIRECT_CALLS_PENDING PID={target.Process.Id}; awaiting verified native calls; IAT unchanged");
                    return false;
                }
            EnsureDirectStartupIdle(target);
            for (long address = target.Base + 0x1C000000; address < target.Base + 0x70000000; address += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)address, CloudDirectCallsites.AllocationBytes, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate near direct dispatch pages");
            long data = block + CloudDirectCallsites.PageBytes;
            PrepareDirectBootstrap(target, block, data);
            for (int i = 0; i < 5; i++)
            {
                long gate = block + i * CloudDirectCallsites.GateStride;
                Write(target.Handle, gate, CloudDirectCallsites.Gate((ulong)gate, (ulong)(data + i * 8)));
                Write(target.Handle, data + i * 8, BitConverter.GetBytes(gate));
            }
            Protect(target.Handle, block, CloudDirectCallsites.PageBytes, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, CloudDirectCallsites.PageBytes))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            foreach (var site in CloudDirectCallsites.Sites)
            {
                byte[] patch = CloudDirectCallsites.Call((ulong)(target.Base + site.Rva), (ulong)(data + site.Slot * 8));
                touched++;
                WriteCode(target.Handle, target.Base + site.Rva, patch);
                if (Read(target.Handle, target.Base + site.Rva, 6)?.SequenceEqual(patch) != true)
                    throw new IOException("直连调用位置写入验证失败。");
            }
            target.DirectGatePage = block;
            target.DirectDispatchPage = data;
            Log($"CLOUD_DIRECT_CALLS_GATED PID={target.Process.Id}; 17 verified native calls; original IAT preserved");
            return true;
        }
        catch
        {
            try
            {
                foreach (var site in CloudDirectCallsites.Sites.Take(touched))
                {
                    byte[] original = CloudDirectCallsites.Original(site);
                    WriteCode(target.Handle, target.Base + site.Rva, original);
                    if (Read(target.Handle, target.Base + site.Rva, 6)?.SequenceEqual(original) != true)
                        throw new IOException("Direct callsite rollback failed");
                }
                if (block != 0 && !CompanionNative.VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch { safe = false; TerminateProcess(target.Handle, 29); }
            throw;
        }
        finally { if (safe) Resume(target); }
        // Keep both pages for the game's lifetime: a released caller may still
        // execute the wait gate while the native initializer returns.
    }
}
