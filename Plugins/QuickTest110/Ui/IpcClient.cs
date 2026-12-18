using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace QuickTestUi110;

internal enum Qt110CommandOp
{
    SetKill = 1,
    SetGod = 2,
    SetDmg100 = 3,
    SetSpeed = 4,
    TriggerOnce = 5,
}

internal readonly record struct Qt110State(
    bool Connected,
    uint Pid,
    bool Installed,
    uint SceneMode,
    bool PlayerReady,
    bool Kill,
    bool God,
    bool Dmg100,
    bool Speed,
    bool DiActive,
    uint Heartbeat);

internal sealed record GameProcessInfo(uint Pid, long CreatedFileTime, string Title, string ExePath, bool Connected)
{
    public string DisplayName
    {
        get
        {
            string tag = Connected ? "已连接" : "未加载";
            string titlePart = string.IsNullOrWhiteSpace(Title) ? "DNF.exe" : Title;
            return $"PID {Pid} · {titlePart}  [{tag}]";
        }
    }
}

internal sealed class IpcClient : IDisposable
{
    private const uint ExpectedMagic = 0x31315149u; // "IQ11"
    private const uint ExpectedVersion = 1u;

    private uint _pid;
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;

    public uint Pid => _pid;

    public bool TryAttach(uint pid)
    {
        if (_pid == pid && _view is not null) return true;
        Detach();
        if (pid == 0) return false;
        try
        {
            var mmf = MemoryMappedFile.OpenExisting($"Local\\DNF110QuickTest.Ctrl.{pid}", MemoryMappedFileRights.ReadWrite);
            var view = mmf.CreateViewAccessor(0, 64, MemoryMappedFileAccess.ReadWrite);
            uint magic = view.ReadUInt32(0);
            uint version = view.ReadUInt32(4);
            uint ownerPid = view.ReadUInt32(8);
            if (magic != ExpectedMagic || version != ExpectedVersion || ownerPid != pid)
            {
                view.Dispose();
                mmf.Dispose();
                return false;
            }
            _mmf = mmf;
            _view = view;
            _pid = pid;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Qt110State ReadState()
    {
        if (_view is null || _pid == 0)
            return default;
        try
        {
            uint magic = _view.ReadUInt32(0);
            if (magic != ExpectedMagic) return default;
            uint installed = _view.ReadUInt32(12);
            uint mode = _view.ReadUInt32(16);
            uint playerReady = _view.ReadUInt32(20);
            uint flags = _view.ReadUInt32(24);
            uint heartbeat = _view.ReadUInt32(28);
            return new Qt110State(
                Connected: true,
                Pid: _pid,
                Installed: installed != 0,
                SceneMode: mode,
                PlayerReady: playerReady != 0,
                Kill: (flags & 1u) != 0,
                God: (flags & 2u) != 0,
                Dmg100: (flags & 4u) != 0,
                Speed: (flags & 8u) != 0,
                DiActive: (flags & 16u) != 0,
                Heartbeat: heartbeat);
        }
        catch
        {
            Detach();
            return default;
        }
    }

    public bool SendCommand(Qt110CommandOp op, int value)
    {
        if (_view is null || _pid == 0) return false;
        try
        {
            long deadline = Environment.TickCount64 + 200;
            while (_view.ReadInt32(32) != _view.ReadInt32(36) && Environment.TickCount64 < deadline)
                Thread.Sleep(5);
            int seq = _view.ReadInt32(32);
            _view.Write(40, (int)op);
            _view.Write(44, value);
            Thread.MemoryBarrier();
            _view.Write(32, unchecked(seq + 1));
            return true;
        }
        catch
        {
            Detach();
            return false;
        }
    }

    public static bool ProbeConnected(uint pid)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting($"Local\\DNF110QuickTest.Ctrl.{pid}", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 16, MemoryMappedFileAccess.Read);
            return view.ReadUInt32(0) == ExpectedMagic && view.ReadUInt32(8) == pid && view.ReadUInt32(12) != 0;
        }
        catch
        {
            return false;
        }
    }

    public void Detach()
    {
        _view?.Dispose();
        _mmf?.Dispose();
        _view = null;
        _mmf = null;
        _pid = 0;
    }

    public void Dispose() => Detach();
}

internal static partial class ProcessScanner
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint handle, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint handle, uint flags, [Out] char[] exeName, ref uint size);

    public static List<GameProcessInfo> FindGameProcesses(string clientDir)
    {
        string expectedExe = Path.GetFullPath(Path.Combine(clientDir, "DNF.exe"));
        var list = new List<GameProcessInfo>();
        Process[] procs;
        try { procs = Process.GetProcessesByName("DNF"); }
        catch { return list; }

        foreach (Process p in procs)
        {
            using (p)
            {
                uint pid = (uint)p.Id;
                nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == 0) continue;
                try
                {
                    if (!GetProcessTimes(h, out long created, out _, out _, out _)) continue;
                    char[] buf = new char[1024];
                    uint len = (uint)buf.Length;
                    string exePath = QueryFullProcessImageName(h, 0, buf, ref len) ? new string(buf, 0, (int)len) : "";
                    if (!string.IsNullOrEmpty(exePath) &&
                        !string.Equals(Path.GetFullPath(exePath), expectedExe, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string title = "";
                    try { title = p.MainWindowTitle ?? ""; } catch { }
                    bool connected = IpcClient.ProbeConnected(pid);
                    list.Add(new GameProcessInfo(pid, created, title, exePath, connected));
                }
                finally
                {
                    CloseHandle(h);
                }
            }
        }
        list.Sort((a, b) => a.Pid.CompareTo(b.Pid));
        return list;
    }
}
