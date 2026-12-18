using System.Text;
using static NpkCompatibility;

internal static class MusicAbsolutePathCompatibility
{
    internal const string ModuleSha256 = "DA233648ED16DFC0C109447784E55995F8A11156D9C9E7C0F1FEB8E6B523473C";
    internal const int WideIat = 0x1051D0;
    internal sealed record OpenSite(string Name, int Call, int Iat, byte[] Signature, string Stub);
    internal static readonly OpenSite[] Sites = [
        new("wide", 0xA34B3, WideIat, Convert.FromHexString("FF15171D0600EB06FF15A71C0600488B4C2470488901488BC84883F8FF752BFF"), MusicAbsolutePathStub.WideCode),
        new("ansi", 0xA34BB, 0x105168, Convert.FromHexString("FF15A71C0600488B4C2470488901488BC84883F8FF752BFF15B01C060083F802"), MusicAbsolutePathStub.AnsiCode)
    ];

    internal static bool Matches(OpenSite site, byte[]? bytes, byte[]? iat) =>
        bytes is not null && bytes.SequenceEqual(site.Signature) && iat is { Length: 8 } && BitConverter.ToInt64(iat) > 0;

    internal static bool ModuleMatches(Native.ModuleEntry module, string expectedPath) =>
        string.Equals(module.Name, "fmodex64.dll", StringComparison.OrdinalIgnoreCase) &&
        Program.SamePath(module.Path, expectedPath) && module.Base.ToInt64() > 0 &&
        Sites.All(site => site.Call + site.Signature.Length <= module.BaseSize && site.Iat + 8 <= module.BaseSize);

    internal static byte[] Payload(OpenSite site, long block, long module, string root)
    {
        if (root != Program.ResourceRoot(root)) throw new InvalidDataException("音乐资源根目录没有使用固定绝对前缀。");
        byte[] code = Convert.FromHexString(site.Stub);
        int offset = (code.Length + 15) & ~15;
        code = Bind(code, 0x1111111111111111, checked(module + site.Iat));
        code = Bind(code, 0x2222222222222222, checked(block + offset));
        if (site.Name == "ansi") code = Bind(code, 0x3333333333333333, checked(module + WideIat));
        byte[] text = Encoding.Unicode.GetBytes(root + "\0");
        var payload = new byte[offset + 4 + text.Length];
        code.CopyTo(payload, 0);
        BitConverter.GetBytes(root.Length).CopyTo(payload, offset);
        text.CopyTo(payload, offset + 4);
        return payload;
    }

    // The wide verification window overlaps the ANSI call. Build each final
    // window using BOTH patches, and check both originals before any mutation.
    internal static byte[] ExpectedWindow(OpenSite site, IReadOnlyList<byte[]> patches)
    {
        byte[] expected = (byte[])site.Signature.Clone();
        for (int i = 0; i < Sites.Length; i++)
        {
            int offset = Sites[i].Call - site.Call;
            if (offset >= 0 && offset + patches[i].Length <= expected.Length)
                patches[i].CopyTo(expected, offset);
        }
        return expected;
    }

    private static bool Matches(OwnedProcess target, long module) => Sites.All(site =>
        Matches(site, Read(target.Handle, checked(module + site.Call), site.Signature.Length), Read(target.Handle, checked(module + site.Iat), 8)));

    private static long FindModule(OwnedProcess target, string expectedPath)
    {
        var module = Native.FindModule(target.Identity.Pid, "fmodex64.dll");
        if (module is null) return 0;
        // VerifyPins held a SHA256-checked, read-only/non-delete-sharing file
        // handle BEFORE creating this descendant. Only that exact path is legal.
        if (!ModuleMatches(module.Value, expectedPath)) throw new InvalidDataException("音乐组件完整路径或映像范围与固定客户端不一致，拒绝修改。");
        return module.Value.Base.ToInt64();
    }

    internal sealed class TransactionFailure : IOException
    {
        internal bool KeepCode { get; }
        internal TransactionFailure(string message, bool keepCode, Exception error) : base(message, error) => KeepCode = keepCode;
    }

    // Delegates permit deterministic write/protection/rollback fault tests
    // without opening any process. The production delegates use the retained
    // OwnedProcess handle after suspension and lineage verification.
    internal static void InstallCalls(IReadOnlyList<byte[]> patches,
        Func<OpenSite, uint, uint> protect, Action<OpenSite, byte[]> write,
        Action<OpenSite> flush, Func<OpenSite, byte[]> read)
    {
        if (patches.Count != Sites.Length || patches.Any(p => p.Length != 6))
            throw new InvalidDataException("音乐事务必须包含两个 6 字节入口。");
        if (!Sites.All(site => read(site).SequenceEqual(site.Signature)))
            throw new InvalidDataException("音乐事务开始前完整原始签名不匹配。");
        var changed = new List<(OpenSite Site, uint Protection)>();
        try
        {
            for (int i = 0; i < Sites.Length; i++)
            {
                var site = Sites[i];
                uint old = protect(site, 0x40);
                // A write may partially succeed before throwing. Record its
                // original protection before the first attempted write.
                changed.Add((site, old));
                write(site, patches[i]);
                flush(site);
                protect(site, old);
            }
            for (int i = 0; i < Sites.Length; i++)
                if (!read(Sites[i]).SequenceEqual(ExpectedWindow(Sites[i], patches)))
                    throw new IOException("音乐入口安装后的完整签名复核失败。");
        }
        catch (Exception installation)
        {
            var failures = new List<Exception>();
            foreach (var item in changed.AsEnumerable().Reverse())
            {
                try
                {
                    protect(item.Site, 0x40);
                    write(item.Site, item.Site.Signature[..6]);
                    flush(item.Site);
                    protect(item.Site, item.Protection);
                }
                catch (Exception error) { failures.Add(error); }
            }
            try
            {
                if (!Sites.All(site => read(site).SequenceEqual(site.Signature)))
                    throw new IOException("回滚后音乐入口完整签名复核失败。");
            }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count != 0)
                throw new TransactionFailure("音乐入口安装及回滚失败；保留可能被引用的兼容代码页。", changed.Count != 0,
                    new AggregateException(new[] { installation }.Concat(failures)));
            throw new TransactionFailure("音乐入口安装失败，两个原始 call、后邻签名与保护已完整恢复。", false, installation);
        }
    }

    internal static void TryInstall(OwnedProcess target, string root)
    {
        target.VerifyLineage();
        if (target.MusicPatched) return;
        string modulePath = Path.Combine(root, "fmodex64.dll");
        long module = FindModule(target, modulePath);
        if (module == 0 || !Matches(target, module))
        {
            if (!target.MusicWaitingLogged)
            {
                target.MusicWaitingLogged = true;
                Program.Log($"WAIT_NATIVE_MUSIC_SIGNATURE pid={target.Identity.Pid} module={module:X}; 固定 FMOD 路径/hash、两个原始 call、后邻签名与实时 IAT 均匹配才修改。");
            }
            return;
        }
        var blocks = new List<long>();
        var patches = new List<byte[]>();
        bool retained = false, suspended = false;
        Exception? primary = null;
        try
        {
            foreach (var site in Sites)
            {
                int size = Payload(site, 0, module, root).Length;
                long block = 0;
                // FMOD lives far from DNF; allocate near the audio module and
                // explicitly verify rel32 before requesting each address.
                for (long near = (checked(module + 0x10000000) + 0xFFFF) & ~0xFFFFL;
                     near < checked(module + 0x70000000); near += 0x10000)
                {
                    _ = RelativeCall(checked(module + site.Call), near);
                    block = Native.VirtualAllocEx(target.Handle, (nint)near, (nuint)size, 0x3000, 0x04).ToInt64();
                    if (block != 0) break;
                }
                if (block == 0) throw Native.Error("无法在 FMOD rel32 范围内分配音乐兼容代码");
                blocks.Add(block);
                byte[] payload = Payload(site, block, module, root);
                patches.Add(RelativeCall(checked(module + site.Call), block));
                Write(target.Handle, block, payload);
                Protect(target.Handle, block, payload.Length, 0x20);
                Flush(target.Handle, block, payload.Length);
            }
            int status = Native.NtSuspendProcess(target.Handle);
            if (status != 0) throw new InvalidOperationException($"无法暂停已归属客户端，NTSTATUS=0x{status:X8}。");
            suspended = true;
            target.VerifyLineage();
            if (FindModule(target, modulePath) != module || !Matches(target, module))
                throw new InvalidDataException("暂停后 FMOD 完整路径、基址、两个原始 call、后邻签名或 IAT 不再匹配，拒绝修改。");
            try
            {
                InstallCalls(patches,
                    (site, protection) => Protect(target.Handle, checked(module + site.Call), 6, protection),
                    (site, bytes) => Write(target.Handle, checked(module + site.Call), bytes),
                    site => Flush(target.Handle, checked(module + site.Call), 6),
                    site => Read(target.Handle, checked(module + site.Call), site.Signature.Length) ?? throw new IOException("读取音乐完整签名失败。"));
                retained = true;
                target.MusicPatched = true;
            }
            catch (TransactionFailure failure)
            {
                retained = failure.KeepCode;
                try { Program.Log($"MUSIC_ROLLBACK_{(retained ? "FAILED" : "OK")} pid={target.Identity.Pid}; {failure.Message}"); }
                catch (Exception logging)
                {
                    throw new TransactionFailure(failure.Message + " 回滚日志写入也失败。", failure.KeepCode,
                        new AggregateException(failure, logging));
                }
                throw;
            }
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            var failures = new List<Exception>();
            if (suspended)
            {
                int status = Native.NtResumeProcess(target.Handle);
                if (status != 0) failures.Add(new InvalidOperationException($"恢复已归属客户端失败，NTSTATUS=0x{status:X8}；请查看日志。"));
            }
            if (!retained)
                foreach (long block in blocks.AsEnumerable().Reverse())
                    if (!Native.VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000)) failures.Add(Native.Error("释放未被引用的音乐兼容代码失败"));
            if (failures.Count != 0)
            {
                if (primary is not null) failures.Insert(0, primary);
                throw new AggregateException("音乐兼容清理未完成；保留原安装/回滚异常，启动不会报告就绪。", failures);
            }
        }
        Program.Log($"MUSIC_ABSOLUTE_PATH_READY pid={target.Identity.Pid} root={root} module={module:X} path={modulePath} sha256={ModuleSha256} sites=A34B3,A34BB");
    }
}
