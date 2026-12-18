using System.Text;
using static NpkCompatibility;

internal static class SoundPathCompatibility
{
    internal sealed record Site(string Name, int Call, int Width, int Target, byte[] Signature, string Stub);
    internal static readonly Site[] Sites = [
        new("directory", 0x3A7DF79, 5, 0x51B3360, Convert.FromHexString("E8E253730133C9E89B587301E856545D01C680C831000001488D0DF893500748"), SoundAbsolutePathStub.DirectoryCode),
        new("archive", 0x51B3A09, 6, NpkCreateFileIat, Convert.FromHexString("FF15A11AFA01488BF04889442478488B5308488D8C2480000000E8881FF4FA90"), SoundAbsolutePathStub.ArchiveCode),
        new("file", 0x5066C8B, 5, 0x648D188, Convert.FromHexString("E8F8644201488BD84885C00F8479010000BF02000000448BC733D2488BC8E8A2"), SoundAbsolutePathStub.FileCode)
    ];
    internal static readonly (int Rva, byte[] Bytes)[] NativeTargets = [
        (0x51B3360, Convert.FromHexString("4863C24C8BC1486BC878488D051F40DD05498BD04803C8E904F5FFFF")),
        (0x648D188, Convert.FromHexString("41B840000000E921FFFFFF"))
    ];

    internal static byte[] Payload(Site site, long block, long image, string root)
    {
        if (root != Program.ResourceRoot(root)) throw new InvalidDataException("音效资源根目录必须是固定绝对前缀。");
        byte[] code = Convert.FromHexString(site.Stub);
        int offset = (code.Length + 15) & ~15;
        code = Bind(code, site.Name == "archive" ? 0x1111111111111111 : 0x3333333333333333, checked(image + site.Target));
        code = Bind(code, 0x2222222222222222, checked(block + offset));
        bool directory = site.Name == "directory";
        byte[] text = Encoding.Unicode.GetBytes((directory ? root + "SoundPacks\\" : root) + "\0");
        byte[] payload = new byte[offset + (directory ? 0 : 4) + text.Length];
        code.CopyTo(payload, 0);
        if (!directory) BitConverter.GetBytes(root.Length).CopyTo(payload, offset);
        text.CopyTo(payload, offset + (directory ? 0 : 4));
        return payload;
    }

    internal static byte[] Patch(Site site, long image, long block) => RelativeCall(checked(image + site.Call), block)[..site.Width];
    internal static byte[] Expected(Site site, byte[] patch)
    {
        if (patch.Length != site.Width) throw new InvalidDataException("音效补丁入口长度不正确。");
        byte[] result = (byte[])site.Signature.Clone(); patch.CopyTo(result, 0); return result;
    }

    internal sealed class TransactionFailure(string message, bool keepCode, Exception cause) : IOException(message, cause)
    { internal bool KeepCode { get; } = keepCode; }

    internal static void InstallCalls(IReadOnlyList<byte[]> patches,
        Func<Site, uint, uint> protect, Action<Site, byte[]> write, Action<Site> flush, Func<Site, byte[]> read)
    {
        if (patches.Count != Sites.Length || Sites.Where((site, i) => patches[i].Length != site.Width).Any())
            throw new InvalidDataException("音效事务必须包含完整的目录、归档与读取入口。");
        if (!Sites.All(site => read(site).SequenceEqual(site.Signature)))
            throw new InvalidDataException("音效事务开始前原始入口签名不匹配。");
        var changed = new List<(Site Site, uint Protection)>();
        try
        {
            for (int i = 0; i < Sites.Length; i++)
            {
                Site site = Sites[i]; uint old = protect(site, 0x40);
                changed.Add((site, old)); // A failed write may already have changed bytes.
                write(site, patches[i]); flush(site); protect(site, old);
            }
            for (int i = 0; i < Sites.Length; i++)
                if (!read(Sites[i]).SequenceEqual(Expected(Sites[i], patches[i])))
                    throw new IOException("音效入口安装后完整签名复核失败。");
        }
        catch (Exception installation)
        {
            var errors = new List<Exception>();
            foreach (var entry in changed.AsEnumerable().Reverse())
                try { protect(entry.Site, 0x40); write(entry.Site, entry.Site.Signature[..entry.Site.Width]); flush(entry.Site); protect(entry.Site, entry.Protection); }
                catch (Exception error) { errors.Add(error); }
            try { if (!Sites.All(site => read(site).SequenceEqual(site.Signature))) errors.Add(new IOException("音效回滚后入口签名复核失败。")); }
            catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new TransactionFailure("音效安装与回滚失败，保留可能被引用的代码。", true, new AggregateException([installation, .. errors]));
            throw new TransactionFailure("音效安装失败，三个入口及页面保护已恢复。", false, installation);
        }
    }

    private static bool Matches(OwnedProcess target) =>
        Sites.All(site => Read(target.Handle, checked(target.Base + site.Call), site.Signature.Length)?.SequenceEqual(site.Signature) == true) &&
        NativeTargets.All(site => Read(target.Handle, checked(target.Base + site.Rva), site.Bytes.Length)?.SequenceEqual(site.Bytes) == true) &&
        Read(target.Handle, checked(target.Base + NpkCreateFileIat), 8) is { } iat && BitConverter.ToInt64(iat) > 0;

    internal static void TryInstall(OwnedProcess target, string root)
    {
        target.VerifyLineage(); if (target.SoundPatched) return;
        if (target.Base == 0) target.Base = Native.ModuleBase(target.Identity.Pid, target.Identity.Image);
        if (target.Base == 0 || !Matches(target))
        {
            if (!target.SoundWaitingLogged) { target.SoundWaitingLogged = true; Program.Log($"WAIT_NATIVE_SOUND_SIGNATURE pid={target.Identity.Pid}; 等待三个原生音效入口与目标函数签名。"); }
            return;
        }
        var blocks = new List<(Site Site, long Address)>(); bool retained = false, suspended = false, unsafeRollback = false;
        try
        {
            int status = Native.NtSuspendProcess(target.Handle);
            if (status != 0) throw new IOException($"无法暂停已归属客户端，NTSTATUS=0x{status:X8}。");
            suspended = true; target.VerifyLineage();
            if (!Matches(target)) throw new InvalidDataException("暂停后音效入口、函数或 IAT 不再匹配。");
            foreach (var site in Sites)
            {
                int size = Payload(site, 0, target.Base, root).Length; long block = 0;
                for (long near = (checked(target.Base + 0x1B000000) + 0xFFFF) & ~0xFFFFL; near < checked(target.Base + 0x70000000); near += 0x10000)
                {
                    _ = Patch(site, target.Base, near);
                    block = Native.VirtualAllocEx(target.Handle, (nint)near, (nuint)size, 0x3000, 0x04).ToInt64(); if (block != 0) break;
                }
                if (block == 0) throw Native.Error("无法为音效兼容分配 rel32 范围内的代码");
                blocks.Add((site, block)); byte[] payload = Payload(site, block, target.Base, root);
                Write(target.Handle, block, payload); Protect(target.Handle, block, payload.Length, 0x20); Flush(target.Handle, block, payload.Length);
            }
            retained = true;
            try
            {
                InstallCalls(blocks.Select(x => Patch(x.Site, target.Base, x.Address)).ToArray(),
                    (site, value) => Protect(target.Handle, target.Base + site.Call, site.Width, value),
                    (site, value) => Write(target.Handle, target.Base + site.Call, value),
                    site => Flush(target.Handle, target.Base + site.Call, site.Width),
                    site => Read(target.Handle, target.Base + site.Call, site.Signature.Length) ?? throw new IOException("音效签名读取失败。"));
            }
            catch (TransactionFailure error) { retained = unsafeRollback = error.KeepCode; throw; }
            target.SoundPatched = true;
        }
        finally
        {
            var errors = new List<Exception>();
            if (suspended && unsafeRollback)
            {
                // A partial call displacement cannot safely execute. Never
                // resume it, even when its allocated destination is retained.
                try
                {
                    target.Verify(true);
                    if (!Native.TerminateProcess(target.Handle, 1)) throw Native.Error("关闭音效回滚失败的已归属客户端失败；保持暂停");
                    Program.Log($"SOUND_UNSAFE_ROLLBACK_CLOSED pid={target.Identity.Pid} createdFileTime={target.Identity.Created} image={target.Identity.Image}; 未恢复未知入口执行。");
                }
                catch (Exception error) { errors.Add(error); }
            }
            else if (suspended)
            {
                int status = Native.NtResumeProcess(target.Handle);
                if (status != 0) errors.Add(new IOException($"恢复已归属客户端失败，NTSTATUS=0x{status:X8}。"));
            }
            if (!retained)
                foreach (var block in blocks)
                    if (!Native.VirtualFreeEx(target.Handle, (nint)block.Address, 0, 0x8000)) errors.Add(Native.Error("释放未引用的音效兼容代码失败"));
            if (errors.Count != 0) throw new AggregateException("音效兼容清理失败。", errors);
        }
        Program.Log($"SOUND_ABSOLUTE_PATH_READY pid={target.Identity.Pid} root={root} directory=3A7DF79 archive=51B3A09 wideFile=5066C8B; 原生音量、焦点和音效解码保持不变。");
    }
}
