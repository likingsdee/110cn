using System.Runtime.InteropServices;

internal readonly record struct Identity(int Pid, int ParentPid, long Created, string Image);

internal sealed class OwnedProcess : IDisposable
{
    internal Identity Identity { get; }
    internal NativeHandle Handle { get; }
    internal OwnedProcess? Parent { get; }
    internal long Exited;
    internal long Base;
    internal bool NpkPatched;
    internal bool MusicPatched;
    internal bool SoundPatched;
    internal bool ExperiencePatched;
    internal bool ExperienceIdentityVerified;
    internal bool ExperienceWaitingLogged;
    internal bool Patched => NpkPatched && MusicPatched && SoundPatched && ExperiencePatched;
    internal bool IsClient;
    internal bool WaitingLogged;
    internal bool MusicWaitingLogged;
    internal bool SoundWaitingLogged;
    internal OwnedProcess(Identity identity, NativeHandle handle, OwnedProcess? parent)
    { Identity = identity; Handle = handle; Parent = parent; }

    internal void Verify(bool mustBeAlive)
    {
        Exited = Ownership.VerifyTrackedIdentity(Identity, mustBeAlive,
            () => Native.Lifetime(Handle), () => Native.Image(Handle));
    }
    internal void VerifyLineage()
    {
        Verify(true);
        var entries = Native.Snapshot();
        var entry = entries.SingleOrDefault(e => e.Pid == Identity.Pid);
        if (entry.Pid != Identity.Pid || entry.Parent != Identity.ParentPid)
            throw new InvalidDataException($"进程父子关系发生变化，拒绝修改 PID={Identity.Pid}。");
        for (var node = this; node.Parent is not null; node = node.Parent)
        {
            node.Parent.Verify(false);
            if (node.Parent.Exited == 0)
            {
                var liveParent = entries.SingleOrDefault(e => e.Pid == node.Parent.Identity.Pid);
                if (liveParent.Pid != node.Parent.Identity.Pid || liveParent.Parent != node.Parent.Identity.ParentPid)
                    throw new InvalidDataException($"祖先进程父子关系不再匹配，拒绝修改 PID={Identity.Pid}。");
            }
            if (!Ownership.IsChild(node.Identity, node.Parent.Identity, node.Parent.Exited))
                throw new InvalidDataException($"进程不属于本次启动器后代，拒绝修改 PID={Identity.Pid}。");
        }
    }
    public void Dispose() => Handle.Dispose();
}

internal static class Ownership
{
    internal static long VerifyTrackedIdentity(Identity identity, bool mustBeAlive,
        Func<(int Pid, long Created, long Exited)> readLifetime, Func<string> readImage)
    {
        void VerifyLifetime((int Pid, long Created, long Exited) current)
        {
            if (current.Pid != identity.Pid || current.Created != identity.Created)
                throw new InvalidDataException($"进程身份发生变化，拒绝修改 PID={identity.Pid}。");
            if (mustBeAlive && current.Exited != 0)
                throw new InvalidDataException($"目标进程已经退出 PID={identity.Pid}。");
        }
        var before = readLifetime();
        VerifyLifetime(before);
        // The retained handle still identifies the previously verified process.
        // Windows can discard its image-name information after normal exit;
        // only exact PID + creation time + confirmed exit allow cached identity.
        if (before.Exited != 0) return before.Exited;
        string image;
        try { image = readImage(); }
        catch (System.ComponentModel.Win32Exception)
        {
            var afterFailure = readLifetime();
            VerifyLifetime(afterFailure);
            if (afterFailure.Exited != 0) return afterFailure.Exited;
            throw; // A live process path-query failure remains a strict failure.
        }
        var after = readLifetime();
        VerifyLifetime(after);
        if (!Program.SamePath(image, identity.Image))
            throw new InvalidDataException($"进程完整路径发生变化，拒绝修改 PID={identity.Pid}。");
        return after.Exited;
    }

    // Creation time alone never authorizes a process: the observed parent PID,
    // retained parent handle and its exact lifetime must agree as well.
    internal static bool IsChild(Identity child, Identity parent, long parentExit) =>
        child.Pid != parent.Pid && child.ParentPid == parent.Pid && child.Created >= parent.Created &&
        (parentExit == 0 || child.Created <= parentExit);

    internal static bool IsClient(Identity identity, string clientImage) =>
        Program.SamePath(identity.Image, clientImage) &&
        string.Equals(Path.GetFileName(identity.Image), "DNF.exe", StringComparison.OrdinalIgnoreCase);

    internal static void RejectExisting(string clientImage)
    {
        foreach (var entry in Native.Snapshot().Where(e => string.Equals(e.Name, "DNF.exe", StringComparison.OrdinalIgnoreCase)))
        {
            using var handle = Native.OpenProcess(Native.Query, false, (int)entry.Pid);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 87) continue; // Process exited between snapshot and open.
                throw new System.ComponentModel.Win32Exception(error, $"无法确认已有 DNF 进程的路径，拒绝启动 PID={entry.Pid}");
            }
            var native = Native.Identity(handle);
            var identity = new Identity((int)entry.Pid, (int)entry.Parent, native.Created, native.Image);
            if (native.Exited == 0 && IsClient(identity, clientImage))
                throw new InvalidOperationException($"本项目客户端已在运行 PID={entry.Pid}，请先关闭后重新启动；兼容工具不会附加已有游戏。");
            Program.Log($"UNRELATED_DNF_REFUSED pid={entry.Pid} image={identity.Image}");
        }
    }

    internal static void Discover(List<OwnedProcess> owned, string clientImage)
    {
        var entries = Native.Snapshot();
        bool added;
        do
        {
            added = false;
            foreach (var entry in entries)
            {
                // A live handle prevents PID reuse from becoming ownership.
                if (owned.Any(n => n.Identity.Pid == entry.Pid && n.Exited == 0)) continue;
                var parents = owned.Where(n => n.Identity.Pid == entry.Parent).ToArray();
                if (parents.Length == 0) continue;
                using var query = Native.OpenProcess(Native.Query, false, (int)entry.Pid);
                if (query.IsInvalid)
                {
                    if (Marshal.GetLastWin32Error() == 87) continue;
                    throw Native.Error($"无法确认启动器子进程身份 PID={entry.Pid}");
                }
                var current = Native.Identity(query);
                if (current.Exited != 0) continue;
                var identity = new Identity((int)entry.Pid, (int)entry.Parent, current.Created, current.Image);
                if (owned.Any(n => n.Identity.Pid == identity.Pid && n.Identity.Created == identity.Created)) continue;
                OwnedProcess? parent = null;
                foreach (var candidate in parents)
                {
                    candidate.Verify(false);
                    if (IsChild(identity, candidate.Identity, candidate.Exited)) { parent = candidate; break; }
                }
                if (parent is null) continue;
                bool isClient = IsClient(identity, clientImage);
                if (!isClient && string.Equals(entry.Name, "DNF.exe", StringComparison.OrdinalIgnoreCase))
                {
                    Program.Log($"WRONG_CLIENT_PATH_REFUSED pid={identity.Pid} image={identity.Image}");
                    continue;
                }
                var handle = Native.OpenProcess(isClient ? Native.PatchAccess : Native.Query, false, identity.Pid);
                if (handle.IsInvalid) { handle.Dispose(); throw Native.Error($"无法访问本次启动的子进程 PID={identity.Pid}"); }
                var node = new OwnedProcess(identity, handle, parent) { IsClient = isClient };
                // Re-snapshot and verify the parent field before retaining an
                // intermediate ancestor. The first Toolhelp entry may refer
                // to a process that exited before OpenProcess acquired a PID.
                try { node.VerifyLineage(); }
                catch
                {
                    bool exited = Native.GetProcessTimes(handle, out _, out var ended, out _, out _) && ended.Value != 0;
                    node.Dispose();
                    if (exited) continue; // An ordinary short-lived helper is not a patch failure.
                    throw;
                }
                owned.Add(node);
                Program.Log($"OWNED_CHILD pid={identity.Pid} parent={identity.ParentPid} createdFileTime={identity.Created} image={identity.Image} client={isClient}");
                added = true;
            }
        } while (added);
    }
}
