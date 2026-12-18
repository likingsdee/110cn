using System.ComponentModel;

internal sealed class OwnedStackSnapshotUnavailableException(long bottom,long top,long sp)
    : Exception($"线程栈快照尚不可用：SP={sp:X} Limit={bottom:X} Base={top:X}");

// Every installer reads a retained handle while its owned game is suspended.
// A terminal snapshot thread has no active native frame. A live thread with
// an unavailable context must defer installation, never authorize a patch.
internal static class OwnedThreadInspection
{
    internal static int StackByteCount(long bottom,long top,long sp)
    {
        if(bottom<=0 || top<=bottom || sp<bottom || sp>top || top-sp>int.MaxValue)
            throw new OwnedStackSnapshotUnavailableException(bottom,top,sp);
        return checked((int)(top-sp));
    }

    internal static bool HasActiveFrame(Func<uint> readExitCode, Func<bool> inspect, Action<Exception>? deferred=null)
    {
        const uint StillActive=259;
        if(readExitCode()!=StillActive)return false;
        try { return inspect(); }
        catch(Exception error) when(error is Win32Exception or InvalidDataException or OwnedStackSnapshotUnavailableException)
        {
            if(readExitCode()!=StillActive)return false;
            // ERROR_GEN_FAILURE can occur while a snapshot thread is still
            // live but its context is unavailable. Resume and let the existing
            // bounded startup loop obtain a fresh snapshot on its next pass.
            if(error is Win32Exception { NativeErrorCode:31 } or OwnedStackSnapshotUnavailableException)
            {
                deferred?.Invoke(error);
                return true;
            }
            throw;
        }
    }
}

internal static partial class Program
{
    static void ReportDeferredThreadSnapshot(Target target,int threadId,Exception error)
    {
        if(target.Seen.Add("THREAD_SNAPSHOT_DEFERRED"))
            Log($"THREAD_SNAPSHOT_DEFERRED pid={target.Process.Id} tid={threadId}; {error.Message}; no patch authorized; retry with a fresh snapshot within startup deadline");
    }
}
