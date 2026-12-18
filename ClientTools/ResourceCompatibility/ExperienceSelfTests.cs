using static ExperienceCompatibility;
using TransactionFailure = SoundPathCompatibility.TransactionFailure;

internal static class ExperienceSelfTests
{
    private const long Image = 0x140000000, ActorAnchor = Image + 0x15050000, ActorStub = Image + 0x15060000, Scene = Image + 0x1A000000;
    private sealed class Memory
    {
        internal readonly Dictionary<long, byte[]> Bytes = [];
        internal readonly Dictionary<long, Page> Pages = [];
        internal Memory()
        {
            Bytes[Image + ReadyMarker] = (byte[])ReadyBytes.Clone();
            foreach (var reader in NativeReaders) Bytes[Image + reader.Rva] = (byte[])reader.Bytes.Clone();
            for (int i = 0; i < Anchors.Length; i++)
            {
                var anchor = Anchors[i]; long stub = i == 0 ? ActorAnchor : Scene + SceneCompatLayout.ActorRaw8Offset;
                Bytes[Image + anchor.Call] = Window(anchor.Signature, Image + anchor.Call, stub);
                Bytes[stub] = BoundStub(anchor.Stub, Image, ReaderRaw);
            }
            Bytes[ActorStub] = BoundStub(Experience32Stub, Image, Reader32);
            Bytes[Scene + SceneCompatLayout.Experience32Offset] = BoundStub(Experience32Stub, Image, Reader32);
            for (int i = 0; i < Sites.Length; i++) Bytes[Image + Sites[i].Call] = Window(Sites[i].Signature, Image + Sites[i].Call, i == 0 ? ActorStub : Scene + SceneCompatLayout.Experience32Offset);
            foreach (long address in Bytes.Keys.Where(address => address < Image + 0x10000000))
            {
                long page = address & ~0xFFFL;
                Pages[page] = new Page(page, Image, 0x1000, 0x1000, 0x20, 0x1000000);
            }
            Pages[ActorAnchor] = new Page(ActorAnchor, ActorAnchor, 0x1000, 0x1000, 0x40, 0x20000);
            Pages[ActorStub] = new Page(ActorStub, ActorStub, 0x1000, 0x1000, 0x40, 0x20000);
            Pages[Scene] = new Page(Scene, Scene, 0x10000, 0x1000, 0x20, 0x20000);
        }
        internal byte[]? Read(long address, int size)
        {
            foreach (var entry in Bytes)
                if (address >= entry.Key && address - entry.Key <= entry.Value.Length - size)
                    return entry.Value.AsSpan(checked((int)(address - entry.Key)), size).ToArray();
            return null;
        }
        internal Page? Query(long address, int size)
        {
            if (Pages.Values.FirstOrDefault(page => address >= page.Base && (ulong)(address - page.Base) < page.Size) is not { Base: > 0 } value) return null;
            // VirtualQueryEx starts at the requested page, not the allocation's first page.
            long first = address & ~0xFFFL;
            return value with { Base = first, Size = value.Size - (ulong)(first - value.Base) };
        }
        internal Snapshot? Capture() => ExperienceCompatibility.Capture(Image, Read, Query);
    }
    private static byte[] Window(byte[] signature, long call, long target)
    {
        byte[] bytes = (byte[])signature.Clone(); bytes[0] = 0xE8;
        BitConverter.GetBytes(checked((int)(target - call - 5))).CopyTo(bytes, 1); return bytes;
    }
    private static void VerifyWindowsQueries(Action<bool, string> check)
    {
        using var process = Native.OpenProcess(Native.PatchAccess, false, Environment.ProcessId);
        if (process.IsInvalid) throw Native.Error("EXP self-test OpenProcess");
        nint block = Native.VirtualAllocEx(process, 0, 0x10000, 0x3000, 0x04);
        if (block == 0) throw Native.Error("EXP self-test VirtualAllocEx");
        try
        {
            if (!Native.VirtualProtectEx(process, block, 0x10000, 0x20, out _)) throw Native.Error("EXP self-test VirtualProtectEx");
            long allocation = block.ToInt64(), image = allocation - 0x1A000000;
            Page? QueryPage(long address, int length) => ExperienceCompatibility.Query(process, address, length);
            foreach (int offset in new[] { 0x4000, 0x4300 })
            {
                Page? page = QueryPage(allocation + offset, 19);
                check(page is { } actual && actual.Base == allocation + 0x4000 && actual.AllocationBase == allocation && actual.Size == 0xC000,
                    "EXP Windows真实查询保留内部页起点 offset=" + offset.ToString("X"));
                check(LauncherPage(QueryPage, image, allocation + offset, offset, 19, true), "EXP Windows真实Scene内部stub接受");
            }
            // An executable tail cannot stand in for the full 64 KiB RX allocation.
            if (!Native.VirtualProtectEx(process, block, 0x1000, 0x04, out _)) throw Native.Error("EXP self-test split protection");
            check(!LauncherPage(QueryPage, image, allocation + 0x4300, 0x4300, 19, true), "EXP Windows前页权限分裂拒绝完整Scene绑定");
        }
        finally
        {
            if (!Native.VirtualFreeEx(process, block, 0, 0x8000)) throw Native.Error("EXP self-test VirtualFreeEx");
        }
    }
    private static void VerifyLauncherHandoff(Action<bool, string> check, Action<Action, string> refuses)
    {
        string root = Path.Combine(Path.GetTempPath(), "DNF100-exp-handoff-" + Guid.NewGuid().ToString("N"));
        string path = LauncherStartupReadiness.PathFor(root);
        var expected = new LauncherStartupReadiness.Proof(1, 10, 1000, 30, 1200, @"C:\client\DNF.exe");
        var memory = new Memory();
        memory.Bytes[Image + Reader64][0] ^= 1;
        int captures = 0;
        void Capture() { captures++; _ = memory.Capture(); }
        try
        {
            // Reproduce the reported boundary: QuestNavigation is present but
            // the native reader is temporarily unavailable during startup.
            check(!LauncherStartupReadiness.RunWhenReady(root, expected, Capture) && captures == 0,
                "EXP 导航标记已存在但完成交接未发布时零读取/写入经验入口");
            foreach (var stale in new[] {
                expected with { LauncherPid = 11 }, expected with { LauncherCreated = 1001 },
                expected with { ClientPid = 31 }, expected with { ClientCreated = 1201 },
                expected with { ClientImage = @"C:\other\DNF.exe" }
            })
            {
                LauncherStartupReadiness.Publish(root, stale);
                check(!LauncherStartupReadiness.RunWhenReady(root, expected, Capture) && captures == 0,
                    "EXP 旧交接/启动器或客户端PID重用/其他路径均不触发经验验证");
            }
            LauncherStartupReadiness.Publish(root, expected);
            // The bootstrap appeared at 2 s and its launcher handed off at 69 s.
            // Replay that poll with the real receipt and without sleeping.
            int delayedInstalls = 0;
            if (69_000 < ClientStartupTimeouts.ResourceDeadline(2_000))
                LauncherStartupReadiness.RunWhenReady(root, expected, () => delayedInstalls++);
            check(delayedInstalls == 1, "已发现客户端在第69秒交接仍能执行经验初始化");
            check(ClientStartupTimeouts.ResourceDeadline(null) == 60_000, "未发现归属客户端的等待仍在60秒截止");
            long lateDiscovery = ClientStartupTimeouts.ResourceDeadline(null) - 1;
            long lastHandoff = lateDiscovery + ClientStartupTimeouts.NativeInstallationMs;
            long resourceEnd = ClientStartupTimeouts.ResourceDeadline(lateDiscovery);
            check(resourceEnd > lastHandoff + 2_000, "最后一轮发现的客户端可完成原生安装和窗口稳定检查");
            check(ClientStartupTimeouts.ResourceProcessWaitMs > resourceEnd, "云登录器等待覆盖完整资源交接");
            refuses(() => LauncherStartupReadiness.RunWhenReady(root, expected, Capture),
                "EXP 本次交接完成后原生读取签名异常继续严格拒绝");
            check(captures == 1, "EXP 完成交接只进入一次真实签名验证");
            memory.Bytes[Image + Reader64] = (byte[])NativeReaders.Single(reader => reader.Rva == Reader64).Bytes.Clone();
            check(LauncherStartupReadiness.RunWhenReady(root, expected, Capture) && captures == 2,
                "EXP 延迟完成安装后接受同一客户端全部原生绑定");
            check(LauncherStartupReadiness.RunWhenReady(root, expected with { ClientImage = @"c:\CLIENT\dnf.exe" }, () => { }),
                "EXP 交接客户端路径按Windows大小写规则匹配");
            Exception fault = new IOException("simulated live signature query failure");
            Exception? actual = null;
            try { LauncherStartupReadiness.RunWhenReady(root, expected, () => throw fault); }
            catch (IOException error) { actual = error; }
            check(ReferenceEquals(fault, actual), "EXP 交接后存活目标读取异常保留原始错误");
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                check(!LauncherStartupReadiness.RunWhenReady(root, expected, Capture) && captures == 2,
                    "EXP 交接暂时锁定返回待就绪且不进入经验验证");
            check(LauncherStartupReadiness.RunWhenReady(root, expected, () => { }),
                "EXP 临时交接锁释放后同一严格身份正常就绪");
            // Exercise the real atomic filesystem handoff while it is replaced.
            var publishing = Task.Run(() => {
                for (int i = 0; i < 20; i++) LauncherStartupReadiness.Publish(root, expected);
            });
            int installed = 0;
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    int before = installed;
                    bool ready = LauncherStartupReadiness.RunWhenReady(root, expected, () => installed++);
                    check(installed == before + (ready ? 1 : 0), "EXP 并发交接只接受完整身份或保持待就绪且不安装");
                }
            }
            finally { publishing.GetAwaiter().GetResult(); }
            File.WriteAllText(path, "{}");
            refuses(() => LauncherStartupReadiness.RunWhenReady(root, expected, Capture), "EXP 缺失身份字段不能成为完成记录");
            File.WriteAllText(path, new string(' ', 4097));
            refuses(() => LauncherStartupReadiness.RunWhenReady(root, expected, Capture), "EXP 超长交接记录拒绝且零经验读取");
            check(captures == 2, "EXP 非法交接不会调用经验读取或写入");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(Path.GetDirectoryName(path)!)) Directory.Delete(Path.GetDirectoryName(path)!);
            string runtime = Path.Combine(root, "runtime");
            if (Directory.Exists(runtime)) Directory.Delete(runtime);
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
    internal static void Run(Action<bool, string> check, Action<Action, string> refuses)
    {
        VerifyLauncherHandoff(check, refuses);
        VerifyWindowsQueries(check);
        check(Sites.Select(site => (site.Call, Convert.ToHexString(site.Signature[..5]))).SequenceEqual(new[] {
            (0x374A40E, "E8DD9C8601"), (0x33FB3EB, "E8008DBB01") }), "EXP 两处精确原始5B调用");
        foreach (Site site in Sites) check(CallTarget(Image + site.Call, site.Signature) == Image + Reader64, "EXP " + site.Name + " 原始 call 指向 U64");
        byte[] bound = BoundStub(Experience32Stub, Image, Reader32);
        check(bound.SequenceEqual(Convert.FromHexString("48C7010000000048B8A08C074501000000FFE0")) && bound.Length == 19, "EXP32 完整19B stub及64位基址绑定独立向量");
        refuses(() => CallTarget(long.MaxValue - 1, [0xE8, 0, 0, 0, 0]), "EXP rel32 目标加法溢出拒绝");
        refuses(() => CallTarget(Image, [0xE9, 0, 0, 0, 0]), "EXP 非call opcode拒绝");
        refuses(() => ExperienceCompatibility.Capture(Image + 1, (_, _) => null, (_, _) => null), "EXP 未对齐映像基址拒绝");
        var fixture = new Memory(); Snapshot snapshot = fixture.Capture() ?? throw new Exception("EXP fixture failed");
        check(!snapshot.Native && snapshot.SceneAllocation == Scene && snapshot.GameAnchor == ActorAnchor && snapshot.Entries.Select(entry => entry.Stub).SequenceEqual(new[] { ActorStub, Scene + SceneCompatLayout.Experience32Offset }), "EXP call、actor anchor、Scene共享布局完整绑定");
        check(Same(snapshot, fixture.Capture()!), "EXP 暂停前后相同快照匹配");
        var legacy=new Memory();
        legacy.Bytes[Image+Anchors[1].Call]=Window(Anchors[1].Signature,Image+Anchors[1].Call,Scene+0x4000);
        legacy.Bytes[Scene+0x4000]=BoundStub(Anchors[1].Stub,Image,ReaderRaw);
        refuses(()=>legacy.Capture(),"EXP 拒绝256B旧槽锚点与512B新场景混用");
        var legacyExperience=new Memory();
        legacyExperience.Bytes[Image+Sites[1].Call]=Window(Sites[1].Signature,Image+Sites[1].Call,Scene+0x4300);
        legacyExperience.Bytes[Scene+0x4300]=BoundStub(Experience32Stub,Image,Reader32);
        refuses(()=>legacyExperience.Capture(),"EXP 拒绝旧经验槽目标，保留原生或新槽完整绑定");
        foreach (string fault in new[] { "short", "split", "allocation", "base", "type", "protection" })
        {
            var memory = new Memory();
            Page? QueryScene(long address, int length)
            {
                Page? value = memory.Query(address, length);
                if (address != Scene || value is not { } page) return value;
                return fault switch {
                    "short" => page with { Size = 0xFFFF },
                    "split" => page with { Size = 0x4000 },
                    "allocation" => page with { AllocationBase = Scene - 0x10000 },
                    "base" => page with { Base = Scene - 0x1000, Size = 0x11000 },
                    "type" => page with { Type = 0x1000000 },
                    _ => page with { Protection = 0x40 }
                };
            }
            refuses(() => ExperienceCompatibility.Capture(Image, memory.Read, QueryScene), "EXP Scene整块查询异常拒绝 " + fault);
        }
        foreach (string fault in new[] { "tail", "opcode", "stub-tail", "stub-target", "stub-short", "scene-call", "scene-stub", "call-protection", "stub-protection", "stub-type", "stub-allocation", "call-guard" })
        {
            var memory = new Memory();
            switch (fault)
            {
                case "tail": memory.Bytes[Image + Sites[0].Call][^1] ^= 1; break;
                case "opcode": memory.Bytes[Image + Sites[0].Call][0] = 0xE9; break;
                case "stub-tail": memory.Bytes[ActorStub][18] ^= 1; break;
                case "stub-target": memory.Bytes[ActorStub][9] ^= 1; break;
                case "stub-short": memory.Bytes[ActorStub] = memory.Bytes[ActorStub][..18]; break;
                case "scene-call": memory.Bytes[Image + Sites[1].Call] = Window(Sites[1].Signature, Image + Sites[1].Call, Scene + 0x4200); break;
                case "scene-stub": memory.Bytes[Scene + SceneCompatLayout.Experience32Offset][9] ^= 1; break;
                case "call-protection": { long key = (Image + Sites[0].Call) & ~0xFFFL; memory.Pages[key] = memory.Pages[key] with { Protection = 0x04 }; break; }
                case "call-guard": { long key = (Image + Sites[0].Call) & ~0xFFFL; memory.Pages[key] = memory.Pages[key] with { Protection = 0x120 }; break; }
                case "stub-protection": memory.Pages[ActorStub] = memory.Pages[ActorStub] with { Protection = 0x20 }; break;
                case "stub-type": memory.Pages[ActorStub] = memory.Pages[ActorStub] with { Type = 0x1000000 }; break;
                case "stub-allocation": memory.Pages[ActorStub] = memory.Pages[ActorStub] with { AllocationBase = ActorStub + 0x10000 }; break;
            }
            refuses(() => memory.Capture(), "EXP " + fault + " 不允许未知形状写入");
        }
        foreach (string waiting in new[] { "marker", "reader", "anchor", "anchor-target", "anchor-page" })
        {
            var memory = new Memory();
            switch (waiting)
            {
                case "marker": memory.Bytes.Remove(Image + ReadyMarker); break;
                case "reader": memory.Bytes[Image + Reader64][0] ^= 1; break;
                case "anchor": memory.Bytes[Image + Anchors[0].Call][^1] ^= 1; break;
                case "anchor-target": memory.Bytes[ActorAnchor][7] ^= 1; break;
                case "anchor-page": memory.Pages[Scene] = memory.Pages[Scene] with { Protection = 0x40 }; break;
            }
            if (waiting == "marker") check(memory.Capture() is null, "EXP 等待固定launcher完成标记");
            else refuses(() => memory.Capture(), "EXP launcher已完成但绑定未知时严格拒绝 " + waiting);
        }
        var native = new Memory();
        foreach (Site site in Sites) native.Bytes[Image + site.Call] = (byte[])site.Signature.Clone();
        Snapshot nativeSnapshot = native.Capture()!; int writes = 0, protects = 0, flushes = 0;
        RestoreCalls(nativeSnapshot, (_, _) => { protects++; return 0x20; }, (_, _) => writes++, _ => flushes++, site => native.Read(Image + site.Call, site.Signature.Length)!);
        check(nativeSnapshot.Native && writes == 0 && protects == 0 && flushes == 0, "EXP 已原生状态幂等且零写入、保护与flush");
        native.Bytes.Remove(Image + ReadyMarker);
        check(native.Capture() is null, "EXP 原生状态但launcher未完成不提前标记就绪");
        var mixed = new Memory(); mixed.Bytes[Image + Sites[0].Call] = (byte[])Sites[0].Signature.Clone();
        check(mixed.Capture() is { Native: false } known && known.Entries[0].Stub == 0, "EXP 已知原生与固定shim混合状态可统一恢复");
        check(!Same(snapshot, mixed.Capture()!), "EXP 暂停前后call变化拒绝");
        var changedProtection = new Memory(); long callPage = (Image + Sites[0].Call) & ~0xFFFL;
        changedProtection.Pages[callPage] = changedProtection.Pages[callPage] with { Protection = 0x80 };
        check(!Same(snapshot, changedProtection.Capture()!), "EXP 暂停前后有效执行权限变化仍拒绝");
        foreach (string fault in new[] { "none", "verify-read", "verify-bindings", "rollback-write", "rollback-protection" }
            .Concat(Sites.SelectMany(site => new[] { "partial-" + site.Name, "protect-" + site.Name, "restore-" + site.Name, "flush-" + site.Name })))
        {
            var memory = new Memory(); Snapshot original = memory.Capture()!;
            var protection = original.Entries.ToDictionary(entry => entry.Site.Name, entry => entry.Protection);
            bool fired = false, rollback = false; int reads = 0; var rollbackOrder = new List<string>();
            TransactionFailure? failure = null;
            try
            {
                RestoreCalls(original, (site, value) => {
                    uint initial = original.Entries.Single(entry => entry.Site == site).Protection;
                    if (!fired && (fault == "protect-" + site.Name && value == 0x40 || fault == "restore-" + site.Name && value == initial))
                    { fired = rollback = true; throw new IOException("simulated protect failure"); }
                    if (fault == "rollback-protection" && rollback && site.Name == "actor" && value == initial) throw new IOException("simulated rollback protection failure");
                    uint old = protection[site.Name]; protection[site.Name] = value; return old;
                }, (site, bytes) => {
                    if (!fired && (fault == "partial-" + site.Name || fault.StartsWith("rollback-", StringComparison.Ordinal) && site.Name == "state"))
                    { bytes[..3].CopyTo(memory.Bytes[Image + site.Call], 0); fired = rollback = true; throw new IOException("simulated partial write"); }
                    if (rollback) rollbackOrder.Add(site.Name);
                    if (fault == "rollback-write" && rollback && site.Name == "actor") throw new IOException("simulated rollback write failure");
                    bytes.CopyTo(memory.Bytes[Image + site.Call], 0);
                }, site => {
                    if (!fired && fault == "flush-" + site.Name) { fired = rollback = true; throw new IOException("simulated flush failure"); }
                }, site => {
                    if (fault == "verify-read" && ++reads == 3) { fired = rollback = true; throw new IOException("simulated verify read failure"); }
                    return memory.Read(Image + site.Call, site.Signature.Length)!;
                }, () => {
                    if (fault == "verify-bindings") { fired = rollback = true; throw new IOException("simulated final binding failure"); }
                    check(memory.Capture() is { Native: true }, "EXP 最终完整绑定复核使用原生U64");
                });
            }
            catch (TransactionFailure error) { failure = error; }
            if (fault == "none")
                check(failure is null && memory.Capture() is { Native: true } && original.Entries.All(entry => protection[entry.Site.Name] == entry.Protection), "EXP 两入口恢复成功、完整签名及原权限保持");
            else if (fault.StartsWith("rollback-", StringComparison.Ordinal))
            {
                check(fired && failure is { KeepCode: true, InnerException: AggregateException } && memory.Read(Image + Sites[1].Call, Sites[1].Signature.Length)!.SequenceEqual(original.Entries[1].Original), "EXP " + fault + " 保留事务异常且继续回滚另一入口");
                check(fault == "rollback-write" ? !memory.Read(Image + Sites[0].Call, Sites[0].Signature.Length)!.SequenceEqual(original.Entries[0].Original) : protection["actor"] != original.Entries[0].Protection,
                    "EXP " + fault + " 确实覆盖未知call或未恢复权限");
            }
            else
            {
                check(fired && failure is { KeepCode: false } && original.Entries.All(entry => memory.Read(Image + entry.Site.Call, entry.Original.Length)!.SequenceEqual(entry.Original) && protection[entry.Site.Name] == entry.Protection), "EXP " + fault + " 完整回滚call、后邻及页面权限");
                check(rollbackOrder.SequenceEqual(Sites.Reverse().Select(site => site.Name).Where(rollbackOrder.Contains)), "EXP " + fault + " 逆序回滚");
            }
        }
        var drift = new Memory(); Snapshot driftSnapshot = drift.Capture()!; drift.Bytes[Image + Sites[1].Call][^1] ^= 1;
        writes = protects = 0;
        refuses(() => RestoreCalls(driftSnapshot, (_, _) => { protects++; return 0x20; }, (_, _) => writes++, _ => { }, site => drift.Read(Image + site.Call, site.Signature.Length)!), "EXP 事务前两个完整窗口统一复核");
        check(writes == 0 && protects == 0, "EXP 暂停后签名变化零写入");
        refuses(() => RestoreCalls(snapshot with { Entries = snapshot.Entries[..1] }, (_, _) => 0x20, (_, _) => { }, _ => { }, site => site.Signature), "EXP 单入口快照拒绝事务");
        var falseNative = snapshot with { Entries = snapshot.Entries.Select(entry => entry with { Stub = 0 }).ToArray() };
        refuses(() => RestoreCalls(falseNative, (_, _) => 0x20, (_, _) => { }, _ => { }, site => snapshot.Entries.Single(entry => entry.Site == site).Original), "EXP 原生状态必须匹配精确U64call而非标志");
        var unsafeFailure = new TransactionFailure("EXP simulated rollback failure", true, new IOException()); Exception? propagated = null; int exitChecks = 0;
        try { Program.TryPatchLiveTarget(() => ++exitChecks == 1 ? 0 : 1, () => throw unsafeFailure); }
        catch (Exception error) { propagated = error; }
        check(ReferenceEquals(unsafeFailure, propagated) && exitChecks == 1, "EXP 回滚未知即使目标退出也不吞成普通退出");
        using var handle = new NativeHandle(); var target = new OwnedProcess(new Identity(1, 0, 1, @"C:\client\DNF.exe"), handle, null);
        for (int mask = 0; mask < 16; mask++)
        {
            target.NpkPatched = (mask & 1) != 0; target.MusicPatched = (mask & 2) != 0; target.SoundPatched = (mask & 4) != 0; target.ExperiencePatched = (mask & 8) != 0;
            check(target.Patched == (mask == 15), "EXP 就绪要求三个资源入口及经验均完成 mask=" + mask);
        }
    }
}
