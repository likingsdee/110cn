using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static NpkCompatibility;
using TransactionFailure = SoundPathCompatibility.TransactionFailure;

// Private evidence: rea-runtime/analysis/level100-protocol-20261013.
// The fixed launcher substitutes a 19-byte U32 reader for these native U64 calls.
internal static class ExperienceCompatibility
{
    internal const int Reader64 = 0x4FB40F0, Reader32 = 0x5078CA0, ReaderRaw = 0x5078CC0;
    internal const int ReadyMarker = 0x2646FEC;
    internal static readonly byte[] ReadyBytes = Convert.FromHexString("BB020000009090");
    internal sealed record Site(string Name, int Call, byte[] Signature);
    internal static readonly Site[] Sites = [
        new("actor", 0x374A40E, Convert.FromHexString("E8DD9C8601488BCBE8959983004883C0184C8BC0488BC8488D50044183E00F743D")),
        new("state", 0x33FB3EB, Convert.FromHexString("E8008DBB01488D4C2474E8A6D8C701488D4C2454E8FCE3C70166448974245C"))
    ];
    internal sealed record Anchor(int Call, int Offset, byte[] Signature, string Stub);
    internal static readonly Anchor[] Anchors = [
        new(0x374DAE7, 0, Convert.FromHexString("E8D4B19201488D4C245CE80ABD92010FB774245C48833D5D94AE06000F848F0B"), "BA1000000048B81111111111111111FFE0"),
        new(0x375209B, SceneCompatLayout.ActorRaw8Offset, Convert.FromHexString("E8206C9201488D4C2458E856779201488D35C73BAE064889742460488BCEE892"), "BA0800000048B81111111111111111FFE0")
    ];
    internal static readonly (int Rva, byte[] Bytes)[] NativeReaders = [
        (Reader64, Convert.FromHexString("40534883EC20488BD9488D4C2430E89D4B0C00488D4C2434E8934B0C008B44243089038B4424348943044883C4205BC3")),
        (Reader32, Convert.FromHexString("488B15195B58058B024883C2048901B904000000488915055B5805E960F9FFFF")),
        (ReaderRaw, Convert.FromHexString("48895C24084889742410574883EC20488B1DEA5A58058BF2448BC2488BD3E81D"))
    ];
    internal const string Experience32Stub = "48C7010000000048B81111111111111111FFE0";
    internal readonly record struct Page(long Base, long AllocationBase, ulong Size, uint State, uint Protection, uint Type);
    internal sealed record Entry(Site Site, byte[] Original, uint Protection, long Stub);
    internal sealed record Snapshot(long Image, long GameAnchor, long SceneAllocation, Entry[] Entries)
    { internal bool Native => Entries.All(entry => entry.Stub == 0); }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInformation
    {
        internal nint BaseAddress, AllocationBase;
        internal uint AllocationProtect;
        internal ushort PartitionId;
        internal nuint RegionSize;
        internal uint State, Protect, Type;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(NativeHandle handle, nint address, out MemoryInformation information, nuint length);

    internal static Page? Query(NativeHandle handle, long address, int length)
    {
        if (VirtualQueryEx(handle, (nint)address, out var value, (nuint)Marshal.SizeOf<MemoryInformation>()) == 0) return null;
        return new Page(value.BaseAddress.ToInt64(), value.AllocationBase.ToInt64(), (ulong)value.RegionSize, value.State, value.Protect, value.Type);
    }
    internal static bool Executable(Page? value, long address, int length)
    {
        if (value is not { } page || address <= 0 || length <= 0 || page.Base > address || page.Base <= 0 ||
            page.State != 0x1000 || (page.Protection & 0x100) != 0 || (page.Protection & 0xFF) is not (0x10 or 0x20 or 0x40 or 0x80)) return false;
        ulong offset = (ulong)(address - page.Base);
        return offset <= page.Size && (ulong)length <= page.Size - offset;
    }
    internal static long CallTarget(long address, byte[] bytes)
    {
        if (bytes.Length < 5 || bytes[0] != 0xE8) throw new InvalidDataException("经验读取入口必须是完整 rel32 call。");
        return checked(address + 5 + BitConverter.ToInt32(bytes, 1));
    }
    internal static byte[] BoundStub(string stub, long image, int reader) => Bind(Convert.FromHexString(stub), 0x1111111111111111, checked(image + reader));
    private static bool TailMatches(byte[]? bytes, byte[] signature) => bytes is not null && bytes.Length == signature.Length && bytes.AsSpan(5).SequenceEqual(signature.AsSpan(5));
    internal static bool LauncherPage(Func<long, int, Page?> query, long image, long stub, int offset, int length, bool scene)
    {
        Page? value = query(stub, length);
        if (!Executable(value, stub, length) || value is not { } page || page.Type != 0x20000 || page.Protection != (scene ? 0x20u : 0x40u)) return false;
        long start = checked(image + (scene ? 0x1A000000 : 0x15000000)), end = checked(image + 0x70000000);
        if (page.AllocationBase < start || page.AllocationBase >= end || (page.AllocationBase & 0xFFFF) != 0 ||
            stub != checked(page.AllocationBase + offset)) return false;
        if (!scene) return true;
        // An interior VirtualQueryEx starts at the requested page (e.g. +0x4000),
        // so verify the full Scene region with a separate query at AllocationBase.
        Page? allocation = query(page.AllocationBase, 0x10000);
        return Executable(allocation, page.AllocationBase, 0x10000) && allocation is { } whole &&
            whole.Base == page.AllocationBase && whole.AllocationBase == page.AllocationBase &&
            whole.Type == 0x20000 && whole.Protection == 0x20;
    }

    internal static Snapshot? Capture(long image, Func<long, int, byte[]?> read, Func<long, int, Page?> query)
    {
        if (image <= 0 || (image & 0xFFFF) != 0) throw new InvalidDataException("经验兼容映像基址不合法。");
        bool BytesAt(int rva, byte[] bytes) => Executable(query(checked(image + rva), bytes.Length), checked(image + rva), bytes.Length) &&
            read(checked(image + rva), bytes.Length)?.SequenceEqual(bytes) == true;
        // This marker establishes SceneCompat ordering, not completion of all
        // launcher installations. External mode also requires the exact owned
        // launcher's completion handoff before entering this strict capture.
        if (!BytesAt(ReadyMarker, ReadyBytes)) return null;
        if (!NativeReaders.All(reader => BytesAt(reader.Rva, reader.Bytes))) throw new InvalidDataException("固定启动器已完成，但经验原生读取函数签名或权限不匹配。");
        var anchorAddresses = new long[Anchors.Length];
        for (int i = 0; i < Anchors.Length; i++)
        {
            Anchor anchor = Anchors[i]; long address = checked(image + anchor.Call);
            byte[]? bytes = read(address, anchor.Signature.Length);
            if (!Executable(query(address, anchor.Signature.Length), address, anchor.Signature.Length) || !TailMatches(bytes, anchor.Signature)) throw new InvalidDataException("固定启动器 Actor anchor 完整签名或权限不匹配。");
            long stub = CallTarget(address, bytes!); byte[] expected = BoundStub(anchor.Stub, image, ReaderRaw);
            if (!LauncherPage(query, image, stub, anchor.Offset, expected.Length, i == 1) || read(stub, expected.Length)?.SequenceEqual(expected) != true) throw new InvalidDataException("固定启动器 Actor anchor stub 或分配绑定不匹配。");
            anchorAddresses[i] = stub;
        }
        long scene = checked(anchorAddresses[1] - SceneCompatLayout.ActorRaw8Offset);
        // Validate even an unreferenced old Scene EXP stub: it binds the native
        // idempotent state to the same completed, fixed launcher allocation.
        byte[] experienceStub = BoundStub(Experience32Stub, image, Reader32);
        long sceneStub = checked(scene + SceneCompatLayout.Experience32Offset);
        if (!LauncherPage(query, image, sceneStub, SceneCompatLayout.Experience32Offset, experienceStub.Length, true) ||
            read(sceneStub, experienceStub.Length)?.SequenceEqual(experienceStub) != true)
            throw new InvalidDataException("场景经验 stub、分配块或 U32 目标绑定不匹配。");
        var entries = new Entry[Sites.Length];
        for (int i = 0; i < Sites.Length; i++)
        {
            Site site = Sites[i]; long address = checked(image + site.Call);
            Page? page = query(address, site.Signature.Length); byte[]? bytes = read(address, site.Signature.Length);
            if (!Executable(page, address, site.Signature.Length) || !TailMatches(bytes, site.Signature))
                throw new InvalidDataException("经验 call 完整签名或页面权限不匹配：" + site.Name);
            long destination = CallTarget(address, bytes!); long stub = 0;
            if (destination != checked(image + Reader64))
            {
                bool sceneSite = i == 1;
                if ((sceneSite && destination != sceneStub) || (!sceneSite && destination == anchorAddresses[0]) ||
                    !LauncherPage(query, image, destination, sceneSite ? SceneCompatLayout.Experience32Offset : 0, experienceStub.Length, sceneSite) ||
                    read(destination, experienceStub.Length)?.SequenceEqual(experienceStub) != true)
                    throw new InvalidDataException("经验 call 未指向已绑定的原生 U64 或固定 U32 stub：" + site.Name);
                stub = destination;
            }
            entries[i] = new Entry(site, bytes!, page!.Value.Protection, stub);
        }
        return new Snapshot(image, anchorAddresses[0], scene, entries);
    }

    internal static bool Same(Snapshot left, Snapshot right) => left.Image == right.Image && left.GameAnchor == right.GameAnchor && left.SceneAllocation == right.SceneAllocation &&
        left.Entries.Length == right.Entries.Length && left.Entries.Zip(right.Entries).All(pair => pair.First.Site == pair.Second.Site &&
            pair.First.Protection == pair.Second.Protection && pair.First.Stub == pair.Second.Stub && pair.First.Original.SequenceEqual(pair.Second.Original));

    internal static void RestoreCalls(Snapshot snapshot, Func<Site, uint, uint> protect,
        Action<Site, byte[]> write, Action<Site> flush, Func<Site, byte[]> read, Action? verify = null)
    {
        if (snapshot.Entries.Length != Sites.Length || snapshot.Entries.Where((entry, i) => entry.Site != Sites[i] || entry.Original.Length != Sites[i].Signature.Length).Any())
            throw new InvalidDataException("经验事务必须包含两个完整、固定入口。");
        if (snapshot.Image <= 0 || snapshot.Entries.Any(entry => !TailMatches(entry.Original, entry.Site.Signature) || entry.Stub < 0 ||
            CallTarget(checked(snapshot.Image + entry.Site.Call), entry.Original) != (entry.Stub == 0 ? checked(snapshot.Image + Reader64) : entry.Stub)))
            throw new InvalidDataException("经验事务快照原调用与目标绑定不匹配。");
        if (!snapshot.Entries.All(entry => read(entry.Site).SequenceEqual(entry.Original))) throw new InvalidDataException("经验事务开始前两个入口发生变化。");
        if (snapshot.Native) return;
        var changed = new List<Entry>();
        try
        {
            foreach (Entry entry in snapshot.Entries)
            {
                uint previous = protect(entry.Site, 0x40);
                changed.Add(entry); // A failing write or protection check may have mutated the page.
                if (previous != entry.Protection) throw new IOException("经验入口原页面权限发生变化。");
                write(entry.Site, entry.Site.Signature[..5]); flush(entry.Site); protect(entry.Site, entry.Protection);
            }
            if (!snapshot.Entries.All(entry => read(entry.Site).SequenceEqual(entry.Site.Signature))) throw new IOException("经验恢复后两个完整入口复核失败。");
            verify?.Invoke();
        }
        catch (Exception installation)
        {
            var errors = new List<Exception>();
            foreach (Entry entry in changed.AsEnumerable().Reverse())
                try { protect(entry.Site, 0x40); write(entry.Site, entry.Original[..5]); flush(entry.Site); protect(entry.Site, entry.Protection); }
                catch (Exception error) { errors.Add(error); }
            try { if (!snapshot.Entries.All(entry => read(entry.Site).SequenceEqual(entry.Original))) errors.Add(new IOException("经验回滚后两个完整入口复核失败。")); }
            catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new TransactionFailure("经验恢复与回滚失败；未知入口不可继续执行。", true, new AggregateException([installation, .. errors]));
            throw new TransactionFailure("经验恢复失败，两个入口与页面权限已回滚。", false, installation);
        }
    }

    internal static void TryInstall(OwnedProcess target)
    {
        target.VerifyLineage();
        if (!target.IsClient || target.Parent is null) throw new InvalidDataException("经验兼容只能修改本次固定启动器的已归属客户端。");
        if (target.ExperiencePatched) return;
        if (!target.ExperienceIdentityVerified)
        {
            using var file = new FileStream(target.Identity.Image, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            if (Convert.ToHexString(SHA256.HashData(file)) != Program.ClientHash) throw new InvalidDataException("经验兼容客户端 SHA256 不匹配。");
            target.VerifyLineage(); target.ExperienceIdentityVerified = true;
        }
        long image = Native.ModuleBase(target.Identity.Pid, target.Identity.Image);
        if (image == 0) return;
        if (target.Base != 0 && target.Base != image) throw new InvalidDataException("经验兼容客户端映像基址发生变化。");
        target.Base = image;
        Snapshot? CaptureNow() => Capture(image, (address, size) => Read(target.Handle, address, size), (address, size) => Query(target.Handle, address, size));
        Snapshot? before = CaptureNow();
        if (before is null)
        {
            if (!target.ExperienceWaitingLogged) { target.ExperienceWaitingLogged = true; Program.Log($"WAIT_NATIVE_EXPERIENCE_SIGNATURE pid={target.Identity.Pid}; 等待固定启动器完成场景兼容与经验 stub 绑定。"); }
            return;
        }
        bool suspended = false; Exception? failure = null;
        try
        {
            int status = Native.NtSuspendProcess(target.Handle);
            if (status != 0) throw new IOException($"无法暂停经验兼容的已归属客户端，NTSTATUS=0x{status:X8}。");
            suspended = true; target.VerifyLineage();
            if (Native.ModuleBase(target.Identity.Pid, target.Identity.Image) != image) throw new InvalidDataException("暂停后经验兼容映像基址变化。");
            Snapshot after = CaptureNow() ?? throw new InvalidDataException("暂停后经验入口或 launcher 绑定不匹配。");
            if (!Same(before, after)) throw new InvalidDataException("暂停前后经验入口、stub 或页面权限变化。");
            RestoreCalls(after, (site, value) => Protect(target.Handle, image + site.Call, 5, value),
                (site, bytes) => Write(target.Handle, image + site.Call, bytes), site => Flush(target.Handle, image + site.Call, 5),
                site => Read(target.Handle, image + site.Call, site.Signature.Length) ?? throw new IOException("经验入口读取失败。"),
                () => {
                    var expected = after with { Entries = after.Entries.Select(entry => entry with { Original = entry.Site.Signature, Stub = 0 }).ToArray() };
                    Snapshot? current = CaptureNow();
                    if (current is null || !current.Native || !Same(expected, current)) throw new IOException("经验事务后原生 U64、stub 绑定或页面权限复核失败。");
                });
        }
        catch (Exception error) { failure = error; }
        if (suspended)
        {
            try
            {
                if (failure is TransactionFailure { KeepCode: true })
                {
                    target.Verify(true);
                    if (!Native.TerminateProcess(target.Handle, 1)) throw Native.Error("关闭经验回滚失败的已归属客户端失败；保持暂停");
                    Program.Log($"EXPERIENCE_UNSAFE_ROLLBACK_CLOSED pid={target.Identity.Pid} createdFileTime={target.Identity.Created}; 未恢复未知入口执行。");
                }
                else
                {
                    int status = Native.NtResumeProcess(target.Handle);
                    if (status != 0) throw new IOException($"恢复经验兼容的已归属客户端失败，NTSTATUS=0x{status:X8}。");
                }
            }
            catch (Exception cleanup)
            {
                failure = new TransactionFailure("经验兼容恢复进程或失败关闭未完成。", true,
                    failure is null ? cleanup : new AggregateException(failure, cleanup));
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        target.ExperiencePatched = true;
        Program.Log($"EXPERIENCE_U64_READY pid={target.Identity.Pid} actor=374A40E state=33FB3EB nativeReader=4FB40F0; 两处原生 U64 读取已统一恢复。");
    }
}
