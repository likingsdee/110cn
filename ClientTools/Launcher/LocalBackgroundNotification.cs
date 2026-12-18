using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Native;

internal static partial class Program
{
    const int NotificationBase = 0, NotificationSize = 8, NotificationState = 16,
        NotificationStatus = 20, NotificationCookie = 24;

    // Kept self-contained because Windows forbids notification callbacks from
    // calling functions in another module. It matches the BaseDllName UTF-16
    // bytes, records DllBase/SizeOfImage, and raises state=1.
    static readonly byte[] NotificationCallback = Convert.FromHexString(LocalBackgroundStubs.Callback);
    static readonly byte[] NotificationRegistrationTemplate = Convert.FromHexString(LocalBackgroundStubs.Registration);

    static void InstallLocalBackgroundNotification(Target target)
    {
        if (target.BackgroundNotificationInstalled) return;
        try
        {
            target.Process.Refresh();
            long ldr = RemoteExport(target, "ntdll.dll", "LdrRegisterDllNotification");
            if (ldr == 0) throw new InvalidOperationException("LdrRegisterDllNotification unavailable");
            long context = VirtualAllocEx(target.Handle, IntPtr.Zero, 0x1000, 0x3000, 0x04).ToInt64();
            long code = VirtualAllocEx(target.Handle, IntPtr.Zero, 0x1000, 0x3000, 0x04).ToInt64();
            if (context == 0 || code == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate PBC notification storage");
            Write(target.Handle, code, NotificationCallback);
            byte[] registration = (byte[])NotificationRegistrationTemplate.Clone();
            BitConverter.GetBytes(code).CopyTo(registration, 0x08);
            BitConverter.GetBytes(context).CopyTo(registration, 0x12);
            BitConverter.GetBytes(context + NotificationCookie).CopyTo(registration, 0x1C);
            BitConverter.GetBytes(ldr).CopyTo(registration, 0x26);
            BitConverter.GetBytes(context + NotificationStatus).CopyTo(registration, 0x32);
            Write(target.Handle, code + 0x200, registration);
            Protect(target.Handle, code, 0x1000, 0x20);
            if (!FlushInstructionCache(target.Handle, (IntPtr)code, 0x1000))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Flush PBC notification code");
            IntPtr thread = CreateRemoteThread(target.Handle, IntPtr.Zero, 0, (IntPtr)(code + 0x200), IntPtr.Zero, 0, out _);
            if (thread == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Register PBC notification");
            try { if (WaitForSingleObject(thread, 10000) != 0) throw new InvalidOperationException("loader notification registration timed out"); }
            finally { CloseHandle(thread); }
            byte[] status = Read(target.Handle, context + NotificationStatus, 4)
                ?? throw new InvalidOperationException("loader notification status unavailable");
            if (BitConverter.ToInt32(status) != 0) throw new InvalidOperationException($"LdrRegisterDllNotification failed NTSTATUS=0x{BitConverter.ToInt32(status):X8}");
            target.BackgroundNotificationStorage = context;
            target.BackgroundNotificationInstalled = true;
            Log("LOCAL_BACKGROUND_NOTIFICATION_INSTALLED");
        }
        catch (Exception error)
        {
            if (target.Seen.Add("PBC notification failure")) Log("LOCAL_BACKGROUND_NOTIFICATION_FAILED " + error.Message);
        }
    }

    static void TryPatchLocalBackgroundFromNotification(Target target)
    {
        if (!target.BackgroundNotificationInstalled || target.BackgroundCallbackPatched) return;
        long context = target.BackgroundNotificationStorage;
        byte[]? stateBytes = Read(target.Handle, context + NotificationState, 4);
        if (stateBytes == null || BitConverter.ToInt32(stateBytes) != 1) return;
        byte[]? baseBytes = Read(target.Handle, context + NotificationBase, 8);
        byte[]? sizeBytes = Read(target.Handle, context + NotificationSize, 4);
        if (baseBytes == null || sizeBytes == null) return;
        long moduleBase = BitConverter.ToInt64(baseBytes);
        uint imageSize = BitConverter.ToUInt32(sizeBytes);
        if (moduleBase == 0 || imageSize < LocalBackgroundRva + LocalBackgroundOriginal.Length)
        {
            Write(target.Handle, context + NotificationState, BitConverter.GetBytes(3)); return;
        }
        Suspend(target);
        try
        {
            if (Read(target.Handle, context + NotificationState, 4)?.SequenceEqual(BitConverter.GetBytes(1)) != true) return;
            long at = moduleBase + LocalBackgroundRva;
            byte[]? current = Read(target.Handle, at, 5);
            if (current?.SequenceEqual(LocalBackgroundCompatible) == true)
            {
                target.BackgroundCallbackPatched = true;
                Write(target.Handle, context + NotificationState, BitConverter.GetBytes(2)); return;
            }
            if (current?.SequenceEqual(LocalBackgroundOriginal) != true)
            {
                Write(target.Handle, context + NotificationState, BitConverter.GetBytes(3));
                Log("LOCAL_BACKGROUND_NOTIFICATION_SIGNATURE_MISMATCH " + Convert.ToHexString(current ?? Array.Empty<byte>())); return;
            }
            WriteCode(target.Handle, at, LocalBackgroundCompatible);
            target.BackgroundCallbackPatched = true;
            Write(target.Handle, context + NotificationState, BitConverter.GetBytes(2));
            Log($"LOCAL_BACKGROUND_CALLBACK_NOTIFICATION rva={LocalBackgroundRva:X} module={moduleBase:X}");
        }
        catch (Exception error)
        {
            try { Write(target.Handle, context + NotificationState, BitConverter.GetBytes(3)); } catch { }
            Log("LOCAL_BACKGROUND_NOTIFICATION_PATCH_FAILED " + error.Message);
        }
        finally { Resume(target); }
    }

    static long RemoteExport(Target target, string moduleName, string export)
    {
        IntPtr localModule = GetModuleHandle(moduleName);
        IntPtr localExport = localModule == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(localModule, export);
        if (localModule == IntPtr.Zero || localExport == IntPtr.Zero) return 0;
        target.Process.Refresh();
        ProcessModule? remoteModule = target.Process.Modules.Cast<ProcessModule>().FirstOrDefault(m => m.ModuleName.Equals(moduleName, StringComparison.OrdinalIgnoreCase));
        return remoteModule == null ? 0 : remoteModule.BaseAddress.ToInt64() + localExport.ToInt64() - localModule.ToInt64();
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateRemoteThread(IntPtr process, IntPtr attributes, nuint stackSize, IntPtr start, IntPtr parameter, uint flags, out uint threadId);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
