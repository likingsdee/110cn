using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace DNF110.CloudLauncher;

/// <summary>
/// 110CN 无注入 TCLS 共享内存启动引擎。
/// 1:1 复刻已实证的 TCLS_SHAREDMEMEMORY{pid} 二进制布局，写入云服务器公网 IP、频道端口、账号 UIN 与 16 字节 HMAC 票据。
/// </summary>
public static class TclsSharedMemoryLauncher
{
    public const int MappingSize = 0x80000;
    public const int NativeTokenLength = 16;

    /// <summary>
    /// 构造 TCLS_SHAREDMEMEMORY{pid} 精确 512KB 二进制负载（供生产启动与逐字节单测复用）。
    /// </summary>
    public static byte[] BuildSharedMemoryPayload(uint pid, string executablePath, string channelHost, int channelPort, uint uin, ReadOnlySpan<byte> token16)
    {
        if (pid == 0) throw new ArgumentOutOfRangeException(nameof(pid), "进程 PID 必须大于 0。");
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("客户端路径不能为空。", nameof(executablePath));
        if (string.IsNullOrWhiteSpace(channelHost)) throw new ArgumentException("频道服务器地址不能为空。", nameof(channelHost));
        if (channelPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(channelPort), "频道端口必须在 1~65535 之间。");
        if (uin == 0) throw new ArgumentOutOfRangeException(nameof(uin), "账号 UIN 必须大于 0。");
        if (token16.Length != NativeTokenLength) throw new ArgumentException("原生票据必须为 16 字节。", nameof(token16));

        byte[] data = new byte[MappingSize];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 64u);
        int cursor = 4 + 64 * 4;

        void AppendRecord(int slotOffset, ReadOnlySpan<byte> payload)
        {
            int size = payload.Length;
            if (cursor + 4 + size > data.Length)
                throw new InvalidOperationException("TCLS 共享内存溢出。");
            int start = cursor;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slotOffset, 4), (uint)start);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(start, 4), (uint)size);
            payload.CopyTo(data.AsSpan(start + 4, size));
            cursor += 4 + size;
        }

        void AppendScalar(int slotOffset, uint value)
        {
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
            AppendRecord(slotOffset, buf);
        }

        AppendScalar(2 * 4, uin);
        AppendRecord(3 * 4, [NativeTokenLength]);
        AppendRecord(4 * 4, token16);
        AppendRecord(5 * 4, new byte[16]);
        AppendScalar(6 * 4, 0u);
        AppendScalar(17 * 4, 1u);
        AppendScalar(18 * 4, 1u);

        int processDirectory = cursor;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20 * 4, 4), (uint)processDirectory);
        cursor += 20 * 4;

        int processTable = cursor;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(processDirectory, 4), (uint)processTable);
        cursor += 16 * 4;

        AppendRecord(processTable, EncodeUtf16Z(executablePath));
        AppendRecord(processTable + 4, EncodeUtf16Z(channelHost));
        AppendScalar(processTable + 8, (uint)channelPort);
        AppendRecord(processTable + 12, [0, 0]);
        AppendScalar(processTable + 16, pid);

        // 回读自验，与 GameLoader 0x152f6/0x1530f 消费偏移严格对齐
        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        int identityRecord = checked((int)U32(8));
        int tokenRecord = checked((int)U32(16));
        int processPidRecord = checked((int)U32(checked((int)U32(checked((int)U32(0x50)))) + 0x10));
        if (U32(identityRecord) != 4 || U32(identityRecord + 4) != uin)
            throw new InvalidOperationException("共享内存 UIN 回读校验失败。");
        if (U32(tokenRecord) != NativeTokenLength)
            throw new InvalidOperationException("共享内存票据长度回读校验失败。");
        if (U32(processPidRecord) != 4 || U32(processPidRecord + 4) != pid)
            throw new InvalidOperationException("共享内存 PID 嵌套结构回读校验失败。");

        return data;
    }

    public sealed class LaunchHandle : IDisposable
    {
        public uint ProcessId { get; }
        private nint process;
        private MemoryMappedFile? mapping;

        internal LaunchHandle(uint processId, nint process, MemoryMappedFile mapping)
        {
            ProcessId = processId;
            this.process = process;
            this.mapping = mapping;
        }

        public void Dispose()
        {
            mapping?.Dispose();
            mapping = null;
            nint handle = Interlocked.Exchange(ref process, nint.Zero);
            if (handle != nint.Zero)
                CloseHandle(handle);
        }
    }

    /// <summary>
    /// 以 CREATE_SUSPENDED 无注入拉起 110CN DNF.exe，写入共享内存并恢复主线程。
    /// 返回的 LaunchHandle 持有命名共享内存句柄；待客户端初始化完成（约数秒后）即可安全释放。
    /// </summary>
    public static LaunchHandle Launch(string clientDirectory, string channelHost, int channelPort, uint uin, byte[] token16)
    {
        string fullDir = Path.GetFullPath(clientDirectory);
        string executable = Path.Combine(fullDir, "DNF.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("未在所选客户端目录找到 DNF.exe。", executable);

        string envBlock = BuildEnvironmentBlock();
        var startupInfo = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        const uint CreateSuspended = 0x00000004;
        const uint CreateUnicodeEnvironment = 0x00000400;

        nint envPtr = Marshal.StringToHGlobalUni(envBlock);
        PROCESS_INFORMATION procInfo = default;
        MemoryMappedFile? mapping = null;
        bool resumed = false;
        try
        {
            bool created = CreateProcessW(
                executable,
                null,
                nint.Zero,
                nint.Zero,
                false,
                CreateSuspended | CreateUnicodeEnvironment,
                envPtr,
                fullDir,
                ref startupInfo,
                out procInfo);
            if (!created)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"无法启动 DNF.exe（Win32 错误码 {err}）。请确认路径正确且未被安全软件拦截。");
            }

            uint pid = procInfo.dwProcessId;
            byte[] payload = BuildSharedMemoryPayload(pid, executable, channelHost, channelPort, uin, token16);
            string mapName = "TCLS_SHAREDMEMEMORY" + pid;
            mapping = MemoryMappedFile.CreateNew(mapName, MappingSize, MemoryMappedFileAccess.ReadWrite);
            using (var accessor = mapping.CreateViewAccessor(0, MappingSize, MemoryMappedFileAccess.Write))
            {
                accessor.WriteArray(0, payload, 0, payload.Length);
                accessor.Flush();
            }

            uint prevSuspend = ResumeThread(procInfo.hThread);
            if (prevSuspend == uint.MaxValue)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"恢复 DNF.exe 主线程失败（Win32 错误码 {err}）。");
            }
            resumed = true;
            var handle = new LaunchHandle(pid, procInfo.hProcess, mapping);
            procInfo.hProcess = nint.Zero;
            mapping = null; // 所有权移交 LaunchHandle
            return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(envPtr);
            if (!resumed && procInfo.hProcess != nint.Zero)
                TerminateProcess(procInfo.hProcess, 1);
            if (procInfo.hThread != nint.Zero) CloseHandle(procInfo.hThread);
            if (procInfo.hProcess != nint.Zero) CloseHandle(procInfo.hProcess);
            mapping?.Dispose();
        }
    }

    /// <summary>检查当前是否有来自目标客户端目录的 DNF.exe 正在运行。</summary>
    public static bool IsClientRunning(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory)) return false;
        string targetExe = Path.GetFullPath(Path.Combine(clientDirectory, "DNF.exe"));
        foreach (var proc in Process.GetProcessesByName("DNF"))
        {
            try
            {
                string? path = proc.MainModule?.FileName;
                if (path is not null && Path.GetFullPath(path).Equals(targetExe, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                // 忽略无权访问的其他进程
            }
            finally { proc.Dispose(); }
        }
        return false;
    }

    private static byte[] EncodeUtf16Z(string text)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(text);
        byte[] result = new byte[bytes.Length + 2];
        bytes.CopyTo(result, 0);
        return result;
    }

    internal static string BuildEnvironmentBlock()
    {
        var entries = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry item in Environment.GetEnvironmentVariables())
        {
            if (item.Key is string k && item.Value is string v)
                entries[k] = v;
        }
        entries["__COMPAT_LAYER"] = "RunAsInvoker";
        entries.Remove("QT110_BAKAL_CLOUD");
        entries.Remove("QT110_BAKAL_FLIP_TEST");

        var sb = new StringBuilder();
        foreach (var kv in entries)
        {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');
        return sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public ushort wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        string? lpCommandLine,
        nint lpProcessAttributes,
        nint lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        nint lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(nint hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(nint hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

}
