using System.Text;
using static SoundPathCompatibility;

internal static class SoundSelfTests
{
    internal static void Run(Action<bool, string> check, Action<Action, string> refuses)
    {
        const long image = 0x140000000, block = 0x160000000;
        string root = Program.ResourceRoot(@"C:\client 资源𠀋\");
        check(Sites.Select(site => (site.Name, site.Call, site.Width, site.Target)).SequenceEqual(new[] {
            ("directory", 0x3A7DF79, 5, 0x51B3360), ("archive", 0x51B3A09, 6, 0x71554B0),
            ("file", 0x5066C8B, 5, 0x648D188) }), "Sound三个固定入口、宽度和原目标正确");
        check(NativeTargets.Select(target => target.Rva).SequenceEqual(new[] { 0x51B3360, 0x648D188 }), "Sound目录和CRT直接函数均有独立原签名");
        foreach (var site in Sites)
        {
            int opcodeWidth = site.Name == "archive" ? 2 : 1;
            check(site.Call + site.Width + BitConverter.ToInt32(site.Signature, opcodeWidth) == site.Target,
                $"Sound {site.Name} 原调用位移指向指定函数或IAT槽");
            byte[] payload = Payload(site, block, image, root);
            int offset = (Convert.FromHexString(site.Stub).Length + 15) & ~15;
            bool directory = site.Name == "directory";
            check(Encoding.Unicode.GetString(payload[(offset + (directory ? 0 : 4))..]) ==
                (directory ? root + "SoundPacks\\" : root) + "\0", $"Sound {site.Name} UTF16根、中文与代理对保持");
            if (!directory) check(BitConverter.ToInt32(payload, offset) == root.Length, $"Sound {site.Name} UTF16长度使用代码单元");
            check(payload.AsSpan(0, offset).IndexOf(BitConverter.GetBytes(image + site.Target)) >= 0,
                $"Sound {site.Name} 绑定正确原生目标地址");
            check(payload.AsSpan(0, offset).IndexOf(BitConverter.GetBytes(block + offset)) >= 0,
                $"Sound {site.Name} 根指针指向字符串或长度前缀布局");
            foreach (long marker in new[] { 0x1111111111111111L, 0x2222222222222222L, 0x3333333333333333L })
                check(payload.AsSpan(0, offset).IndexOf(BitConverter.GetBytes(marker)) < 0, $"Sound {site.Name} 无未绑定标记{marker:X}");
            byte[] patch = Patch(site, image, block);
            check(patch.Length == site.Width && patch[0] == 0xE8 &&
                image + site.Call + 5 + BitConverter.ToInt32(patch, 1) == block &&
                (site.Width == 5 || patch[5] == 0x90), $"Sound {site.Name} rel32及原调用宽度正确");
            byte[] expected = Expected(site, patch);
            check(expected.AsSpan(0, site.Width).SequenceEqual(patch) &&
                expected.AsSpan(site.Width).SequenceEqual(site.Signature.AsSpan(site.Width)), $"Sound {site.Name} 完整窗口保留后邻字节");
            refuses(() => Expected(site, new byte[site.Width - 1]), $"Sound {site.Name} 错误补丁宽度被拒绝");
            refuses(() => Payload(site, 0, image, @"C:\client"), $"Sound {site.Name} 缺少绝对目录尾分隔符被拒绝");
            refuses(() => Payload(site, 0, image, "relative\\"), $"Sound {site.Name} 相对根目录被拒绝");
            refuses(() => Patch(site, image, image + site.Call + int.MaxValue + 6L), $"Sound {site.Name} rel32越界被拒绝");
        }
        byte[][] patches = Sites.Select((site, i) => Patch(site, image, block + i * 0x1000)).ToArray();
        foreach (var bad in Sites)
        {
            int writes = 0, protects = 0;
            refuses(() => InstallCalls(patches, (_, _) => { protects++; return 0x20; },
                (_, _) => writes++, _ => { }, site => {
                    byte[] bytes = (byte[])site.Signature.Clone();
                    if (site == bad) bytes[^1] ^= 1;
                    return bytes;
                }), $"Sound {bad.Name} 原后邻签名不符在安装前拒绝");
            check(writes == 0 && protects == 0, $"Sound {bad.Name} 原签名拒绝时零写入与保护修改");
        }
        refuses(() => InstallCalls(patches[..2], (_, _) => 0x20, (_, _) => { }, _ => { }, site => site.Signature), "Sound缺失入口时拒绝事务");
        byte[][] wrongWidth = patches.Select(bytes => (byte[])bytes.Clone()).ToArray(); wrongWidth[2] = new byte[6];
        refuses(() => InstallCalls(wrongWidth, (_, _) => 0x20, (_, _) => { }, _ => { }, site => site.Signature), "Sound错误直接call宽度时拒绝事务");

        foreach (string fault in new[] { "none", "verify-read", "rollback-write", "rollback-protection" }
            .Concat(Sites.SelectMany(site => new[] { "partial-" + site.Name, "restore-" + site.Name, "flush-" + site.Name, "protect-" + site.Name })))
        {
            var memory = Sites.ToDictionary(site => site.Name, site => (byte[])site.Signature.Clone());
            var originalProtection = Sites.Select((site, i) => (site.Name, Value: new uint[] { 0x20, 0x02, 0x80 }[i])).ToDictionary(x => x.Name, x => x.Value);
            var protection = new Dictionary<string, uint>(originalProtection);
            var rollbackOrder = new List<string>();
            bool fired = false, rollingBack = false;
            int writes = 0, reads = 0;
            TransactionFailure? failure = null;
            try
            {
                InstallCalls(patches, (site, value) => {
                    if (!fired && ((fault == "restore-" + site.Name && value == originalProtection[site.Name]) ||
                        (fault == "protect-" + site.Name && value == 0x40)))
                    { fired = rollingBack = true; throw new IOException("simulated install protection failure"); }
                    if (fault == "rollback-protection" && rollingBack && site.Name == "archive" && value == originalProtection[site.Name])
                        throw new IOException("simulated rollback protection failure");
                    uint previous = protection[site.Name]; protection[site.Name] = value; return previous;
                }, (site, bytes) => {
                    writes++;
                    if (!fired && (fault == "partial-" + site.Name || (fault.StartsWith("rollback-", StringComparison.Ordinal) && site.Name == "file")))
                    { bytes[..3].CopyTo(memory[site.Name], 0); fired = rollingBack = true; throw new IOException("simulated partial write"); }
                    if (rollingBack) rollbackOrder.Add(site.Name);
                    if (fault == "rollback-write" && rollingBack && site.Name == "archive") throw new IOException("simulated rollback write failure");
                    bytes.CopyTo(memory[site.Name], 0);
                }, site => {
                    if (!fired && fault == "flush-" + site.Name)
                    { fired = rollingBack = true; throw new IOException("simulated install flush failure"); }
                }, site => {
                    reads++;
                    if (fault == "verify-read" && reads == Sites.Length + 1)
                    { fired = rollingBack = true; throw new IOException("simulated post-install read failure"); }
                    return (byte[])memory[site.Name].Clone();
                });
            }
            catch (TransactionFailure error) { failure = error; }
            if (fault == "none")
            {
                check(failure is null && writes == Sites.Length && protection.All(x => x.Value == originalProtection[x.Key]), "Sound三入口事务成功并恢复各自原保护");
                check(Sites.Select((site, i) => memory[site.Name].SequenceEqual(Expected(site, patches[i]))).All(value => value), "Sound安装后复核三个完整签名窗口");
            }
            else if (fault.StartsWith("rollback-", StringComparison.Ordinal))
            {
                check(fired && failure is { KeepCode: true } && failure.InnerException is AggregateException,
                    $"Sound {fault} 保留可能被引用代码并保留安装和回滚异常");
                check(memory["directory"].SequenceEqual(Sites[0].Signature), $"Sound {fault} 某入口回滚失败不阻止其它入口恢复");
                check(fault == "rollback-write" ? !memory["archive"].SequenceEqual(Sites[1].Signature) : protection["archive"] != originalProtection["archive"],
                    $"Sound {fault} 故障确实覆盖未恢复字节或保护");
            }
            else
            {
                check(fired && failure is { KeepCode: false }, $"Sound {fault} 完整回滚后允许释放代码");
                check(Sites.All(site => memory[site.Name].SequenceEqual(site.Signature)) && protection.All(x => x.Value == originalProtection[x.Key]),
                    $"Sound {fault} 完整原call、后邻和页面保护恢复");
                check(rollbackOrder.SequenceEqual(Sites.Reverse().Select(site => site.Name).Where(name => rollbackOrder.Contains(name))),
                    $"Sound {fault} 已修改入口按逆序回滚");
            }
        }
        var unsafeFailure = new TransactionFailure("simulated unsafe rollback", true, new IOException());
        Exception? propagated = null; int exitChecks = 0;
        try { Program.TryPatchLiveTarget(() => ++exitChecks == 1 ? 0 : 1, () => throw unsafeFailure); }
        catch (Exception error) { propagated = error; }
        check(ReferenceEquals(propagated, unsafeFailure) && exitChecks == 1,
            "Sound未知入口失败即使关闭目标也不会作为正常退出吞掉");
        int installed = 0;
        check(Program.TryPatchLiveTarget(() => 0, () => installed++, () => installed++, () => installed++) && installed == 3,
            "Sound三个资源安装阶段全部执行后才允许成功");
        using var handle = new NativeHandle();
        var target = new OwnedProcess(new Identity(1, 0, 1, @"C:\client\DNF.exe"), handle, null) { ExperiencePatched = true };
        for (int mask = 0; mask < 8; mask++)
        {
            target.ExperiencePatched = true;
            target.NpkPatched = (mask & 1) != 0; target.MusicPatched = (mask & 2) != 0; target.SoundPatched = (mask & 4) != 0;
            check(target.Patched == (mask == 7), $"Sound就绪仅接受NPK、Music、Sound全部完成 mask={mask}");
        }
    }
}
