using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Matched client only: consume and free opcode1928's queue item without
// beginning a frame. Heartbeat1715, gameplay and telemetry1930 retain their paths.
internal static class LocalTelemetrySuppression
{
    internal static readonly (int Rva, string Original, string Replacement)[] Sites =
    [
        (0x3A49691, "E8CA6B5601", "E90B000000"),
        (0x3A496BD, "E89E6B5601", "E90B000000"),
        (0x3A496DF, "E87C6B5601", "E913000000")
    ];
    internal static void Validate(Func<int, byte[]?> read)
    {
        foreach (var site in Sites)
            if (read(site.Rva)?.AsSpan().SequenceEqual(Convert.FromHexString(site.Original)) != true)
                throw new InvalidDataException("本地后台上报入口版本不匹配，未启用抑制。");
    }
    internal static bool HasActiveFrame(long imageBase, long ip, ReadOnlySpan<byte> stack)
    {
        bool Inside(long value) => value >= imageBase + 0x3A49660 && value <= imageBase + 0x3A496F7;
        if (Inside(ip)) return true;
        // Conservative raw-stack check, including a consumer waiting inside a
        // callee. An incidental matching value defers installation as well.
        for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
            if (Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[offset..]))) return true;
        return false;
    }
}

internal static partial class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetProcessIdOfThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetThreadContext(IntPtr thread, IntPtr context);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeThread(IntPtr thread, out uint exitCode);
    static uint ReadOwnedThreadExitCode(IntPtr handle,int threadId)
    {
        if(!GetExitCodeThread(handle,out uint exitCode))
            throw new Win32Exception(Marshal.GetLastWin32Error(),$"无法复核线程退出状态 TID={threadId}");
        return exitCode;
    }
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationThread(IntPtr thread, int informationClass, byte[] data, int size, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateProcess(IntPtr process, uint exitCode);

    // Called while the owned process is suspended, before any codec changes.
    // Deferring an in-flight consumer prevents skipping commit for a frame it
    // had already begun before the patch. No arbitrary sleep makes this safe.
    static bool IsLocalTelemetryIdle(Target target)
    {
        foreach (ProcessThread thread in target.Process.Threads)
        {
            using (thread)
            {
                IntPtr handle = OpenThread(0x48, false, checked((uint)thread.Id));
                if (handle == IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87)return false; // Snapshot thread disappeared: defer before any writes.
                    throw new Win32Exception(error,$"无法读取客户端线程 PID={target.Process.Id} TID={thread.Id}");
                }
                IntPtr allocation = Marshal.AllocHGlobal(0x4E0);
                try
                {
                    bool active=OwnedThreadInspection.HasActiveFrame(
                        () => ReadOwnedThreadExitCode(handle,thread.Id), () => {
                    if (GetProcessIdOfThread(handle) != target.Process.Id)
                        throw new InvalidDataException("后台上报线程不属于当前客户端。");
                    IntPtr context = (IntPtr)((allocation.ToInt64() + 15) & ~15L);
                    Marshal.Copy(new byte[0x4D0], 0, context, 0x4D0);
                    Marshal.WriteInt32(context, 0x30, 0x100001); // AMD64 CONTEXT_CONTROL.
                    if (!GetThreadContext(handle, context)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip = Marshal.ReadInt64(context, 0xF8), sp = Marshal.ReadInt64(context, 0x98);
                    byte[] basic = new byte[48];
                    if (NtQueryInformationThread(handle, 0, basic, basic.Length, out int returned) != 0 || returned != basic.Length)
                        throw new InvalidDataException("无法核对后台上报线程的栈边界。");
                    long teb = BitConverter.ToInt64(basic, 8);
                    byte[] bounds = Read(target.Handle, checked(teb + 8), 16)
                        ?? throw new InvalidDataException("无法读取客户端线程栈边界。");
                    long top = BitConverter.ToInt64(bounds), bottom = BitConverter.ToInt64(bounds, 8);
                    int stackBytes=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                    byte[] stack = Read(target.Handle, sp, stackBytes)
                        ?? throw new InvalidDataException("无法核对客户端线程的活动发送帧。");
                    return LocalTelemetrySuppression.HasActiveFrame(target.Base, ip, stack);
                    },error=>ReportDeferredThreadSnapshot(target,thread.Id,error));
                    if(active)return false;
                }
                finally { Marshal.FreeHGlobal(allocation); Native.CloseHandle(handle); }
            }
        }
        return true;
    }
}
