using System.ComponentModel;
using System.Runtime.InteropServices;

internal static partial class Program
{
    // This mode never searches for, opens, loads into, or installs in a DNF process.
    // Exercise exactly the production stub in a remote thread of this test process.
    private static int RunRemoteLoadTests(string dll)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new LoaderException(12, "Remote load tests require Windows x64.");
        var image = PeImage.Read(dll);
        foreach (string name in RequiredExports) image.Export(name);
        uint pid = (uint)Environment.ProcessId;
        SafeKernelHandle handle = Native.OpenProcess(0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400 | 0x1000 | 0x100000, false, pid);
        if (handle.IsInvalid) { handle.Dispose(); Native.Fail("OpenProcess (self-test only)"); }
        if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _))
        {
            handle.Dispose();
            Native.Fail("GetProcessTimes (self-test only)");
        }
        using var target = new Target(pid, created, handle);
        void VerifyOwnProcess()
        {
            if (target.Pid != (uint)Environment.ProcessId || Native.WaitForSingleObject(target.Handle, 0) != 0x102 ||
                !Native.GetProcessTimes(target.Handle, out long current, out _, out _, out _) || current != created)
                throw new LoaderException(27, "Self-test process identity changed.");
        }
        if (target.Modules().Any(m => SamePath(m.Path, dll)))
            throw new LoaderException(21, "Self-test DLL is unexpectedly already loaded.");
        TestLegacySelfLoad(target, dll, VerifyOwnProcess);
        RemoteLoadResult success = RemoteLoadLibrary(target, dll, VerifyOwnProcess);
        if (success.Module == 0 || success.Error != 0 || success.ThreadExitCode != RemoteLoadComplete)
            throw new LoaderException(32, $"Self-test load failed: module=0x{success.Module.ToInt64():X16}, Win32={success.Error}, thread=0x{success.ThreadExitCode:X8}.");
        try
        {
            Module? module = target.Modules().SingleOrDefault(m => m.Base == success.Module && SamePath(m.Path, dll));
            if (module is null || module.Size != image.SizeOfImage || Native.GetModuleHandleW(dll) != success.Module ||
                (ulong)success.Module.ToInt64() <= uint.MaxValue)
                throw new LoaderException(32, "Self-test did not preserve and verify the complete 64-bit HMODULE.");
            Console.WriteLine($"PASS self-process LoadLibraryExW(flags=0x{RemoteLoadFlags:X8}): HMODULE=0x{success.Module.ToInt64():X16}; Win32=0; thread=0x{success.ThreadExitCode:X8}; base/path/size verified.");
        }
        finally
        {
            if (!Native.FreeLibrary(success.Module)) Native.Fail("FreeLibrary (self-test only)");
        }
        string missing = Path.Combine(Path.GetDirectoryName(dll)!, $"quicktest-missing-{Guid.NewGuid():N}.dll");
        RemoteLoadResult failure = RemoteLoadLibrary(target, missing, VerifyOwnProcess);
        if (failure.Module != 0 || failure.Error != 126 || failure.ThreadExitCode != RemoteLoadComplete)
        {
            if (failure.Module != 0) Native.FreeLibrary(failure.Module);
            throw new LoaderException(32, $"Missing-file test failed: module=0x{failure.Module.ToInt64():X16}, Win32={failure.Error}, thread=0x{failure.ThreadExitCode:X8}.");
        }
        Console.WriteLine($"PASS missing DLL: HMODULE=0; Win32=126 ({new Win32Exception(126).Message}); thread=0x{failure.ThreadExitCode:X8}.");
        Console.WriteLine("PASS production x64 load stub ABI, same-thread last-error capture, and full-width result. No DNF process was accessed and no InstallCompanion100 call was made.");
        return 0;
    }

    private static void TestLegacySelfLoad(Target target, string dll, Action verify)
    {
        nint load = ResolveRemoteSystemApi(target, "LoadLibraryW");
        byte[] path = System.Text.Encoding.Unicode.GetBytes(dll + '\0');
        nint remote = Native.VirtualAllocEx(target.Handle, 0, (nuint)path.Length, 0x3000, 0x04);
        if (remote == 0) Native.Fail("VirtualAllocEx (legacy self-test)");
        bool canRelease = true;
        try
        {
            WriteRemote(target, remote, path);
            verify();
            uint exit = Call(target, load, remote, "LoadLibraryW (legacy self-test)", () => canRelease = false);
            verify();
            Module? module = target.Modules().SingleOrDefault(m => SamePath(m.Path, dll));
            if (module is null)
                throw new LoaderException(32, $"Legacy self-process LoadLibraryW did not load the DLL; DWORD thread exit=0x{exit:X8}.");
            try
            {
                if (exit != unchecked((uint)module.Base.ToInt64()) || Native.GetModuleHandleW(dll) != module.Base)
                    throw new LoaderException(32, $"Legacy self-process LoadLibraryW handle mismatch; DWORD thread exit=0x{exit:X8}.");
                Console.WriteLine($"PASS legacy self-process CreateRemoteThread(LoadLibraryW): DWORD exit=0x{exit:X8}; full HMODULE=0x{module.Base.ToInt64():X16}; exact path verified.");
            }
            finally
            {
                if (!Native.FreeLibrary(module.Base)) Native.Fail("FreeLibrary (legacy self-test only)");
            }
        }
        finally { if (canRelease) FreeRemote(target, remote); }
    }
}
