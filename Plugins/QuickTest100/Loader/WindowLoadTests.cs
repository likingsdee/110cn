using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

internal static partial class Program
{
    private static int RunWindowLoadTests(string dll)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new LoaderException(12, "Window load tests require Windows x64.");
        var image = PeImage.Read(dll);
        foreach (string name in RequiredExports) image.Export(name);
        string host = Environment.ProcessPath ?? throw new LoaderException(32, "Cannot identify the self-test host.");
        string token = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--window-probe-child");
        start.ArgumentList.Add(token);
        using Process child = Process.Start(start) ?? throw new LoaderException(32, "Could not start the private hidden helper.");
        nint window = 0;
        try
        {
            string? ready;
            try { ready = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
            catch (TimeoutException) { throw new LoaderException(32, "Private hidden helper did not become ready within 5 seconds."); }
            string[] parts = ready?.Split(' ') ?? [];
            if (parts.Length != 5 || parts[0] != "WINDOW_PROBE_READY" || parts[1] != token ||
                !uint.TryParse(parts[2], out uint pid) || pid != (uint)child.Id || pid == (uint)Environment.ProcessId ||
                !uint.TryParse(parts[3], out uint expectedThread) || expectedThread == 0 ||
                !long.TryParse(parts[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long rawWindow) || rawWindow <= 0)
                throw new LoaderException(32, $"Private hidden helper returned an invalid ready message: {ready}");
            window = (nint)rawWindow;
            if (WindowNative.GetWindowThreadProcessId(window, out uint windowPid) != expectedThread || windowPid != pid ||
                WindowNative.IsWindowVisible(window))
                throw new LoaderException(32, "Private helper window is not hidden or has an unexpected owner.");
            SafeKernelHandle handle = Native.OpenProcess(0x0010 | 0x0400 | 0x1000 | 0x100000, false, pid);
            if (handle.IsInvalid) { handle.Dispose(); Native.Fail("OpenProcess (private window helper)"); }
            if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _))
            {
                handle.Dispose();
                Native.Fail("GetProcessTimes (private window helper)");
            }
            using var target = new Target(pid, created, handle);
            void VerifyHelper()
            {
                var name = new System.Text.StringBuilder(32768);
                uint length = (uint)name.Capacity;
                if (target.Pid != (uint)child.Id || Native.WaitForSingleObject(handle, 0) != 0x102 ||
                    !Native.GetProcessTimes(handle, out long current, out _, out _, out _) || current != created ||
                    !Native.QueryFullProcessImageNameW(handle, 0, name, ref length) || !SamePath(name.ToString(), host))
                    throw new LoaderException(27, "Private helper process identity changed.");
            }
            VerifyHelper();
            if (target.Modules().Any(m => SamePath(m.Path, dll)))
                throw new LoaderException(32, "Probe DLL was already loaded in the private helper; cross-process coverage would be invalid.");
            WindowLoadResult result = WindowLoadCore(target, dll, image, window, VerifyHelper, requireVisible: false);
            if (result.InstallCode != 0x102 || result.CompanionStatus != 0x102 || result.QuickStatus != 0 || result.Error != 0)
                throw new LoaderException(32, $"Private helper callback did not reject the foreign image with features off: install=0x{result.InstallCode:X8}, companion=0x{result.CompanionStatus:X8}, quick=0x{result.QuickStatus:X8}, error={result.Error}.");
            Console.WriteLine($"PASS cross-process WH_GETMESSAGE callback: hidden helper PID={pid}, existing message thread={expectedThread}, full HMODULE=0x{result.Module.ToInt64():X16}; base/path/size/hash verified.");
            Console.WriteLine("PASS native foreign-image rejection 0x102, companion=0x102, quick=0; unique version-2 PID/nonce result verified. No DNF process was searched or accessed.");
            bool duplicateRejected = false;
            try { WindowLoadCore(target, dll, image, window, VerifyHelper, requireVisible: false); }
            catch (LoaderException e) when (e.Code == 21) { duplicateRejected = true; }
            if (!duplicateRejected) throw new LoaderException(32, "A second window load was not rejected for the already loaded probe DLL.");
            Console.WriteLine("PASS real module snapshot rejects a second window load before hook registration or installation.");
            return 0;
        }
        finally
        {
            // Only this invocation's newly spawned helper is eligible for exit.
            // Its pinned DLL is released by process exit, never by target FreeLibrary.
            if (!child.HasExited)
            {
                if (window != 0) WindowNative.PostMessageW(window, 0x10, 0, 0);
                if (!child.WaitForExit(5000))
                {
                    child.Kill(entireProcessTree: false);
                    child.WaitForExit(5000);
                }
            }
        }
    }

    private static int RunWindowProbeChild(string token)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new LoaderException(12, "Private window helper requires Windows x64.");
        nint instance = WindowNative.GetModuleHandleW(null);
        WindowNative.WindowProc procedure = (window, message, wparam, lparam) =>
        {
            if (message == 0x10) { WindowNative.DestroyWindow(window); return 0; }
            if (message == 2) { WindowNative.PostQuitMessage(0); return 0; }
            return WindowNative.DefWindowProcW(window, message, wparam, lparam);
        };
        var windowClass = new WindowNative.WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowNative.WindowClass>(),
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
            Instance = instance,
            ClassName = "QuickTestPrivateWindow." + token
        };
        if (WindowNative.RegisterClassExW(ref windowClass) == 0) Native.Fail("RegisterClassExW (private helper)");
        nint windowHandle = WindowNative.CreateWindowExW(0, windowClass.ClassName, "QuickTest private hidden helper", 0,
            0, 0, 1, 1, 0, 0, instance, 0);
        if (windowHandle == 0) Native.Fail("CreateWindowExW (private helper)");
        using var watchdog = new Timer(_ => WindowNative.PostMessageW(windowHandle, 0x10, 0, 0), null, 20000, Timeout.Infinite);
        try
        {
            uint thread = WindowNative.GetWindowThreadProcessId(windowHandle, out uint pid);
            if (thread == 0 || pid != (uint)Environment.ProcessId || WindowNative.IsWindowVisible(windowHandle))
                throw new LoaderException(32, "Private helper window identity or visibility is invalid.");
            Console.WriteLine($"WINDOW_PROBE_READY {token} {pid} {thread} {windowHandle.ToInt64():X}");
            Console.Out.Flush();
            int status;
            while ((status = WindowNative.GetMessageW(out WindowNative.WindowMessage message, 0, 0, 0)) > 0)
            {
                WindowNative.TranslateMessage(ref message);
                WindowNative.DispatchMessageW(ref message);
            }
            if (status < 0) Native.Fail("GetMessageW (private helper)");
            return 0;
        }
        finally
        {
            if (WindowNative.IsWindow(windowHandle)) WindowNative.DestroyWindow(windowHandle);
            GC.KeepAlive(procedure);
        }
    }
}
