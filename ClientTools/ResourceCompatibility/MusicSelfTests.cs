using System.Text;
using static MusicAbsolutePathCompatibility;

internal static class MusicSelfTests
{
    internal static void Run(Action<bool, string> check, Action<Action, string> refuses)
    {
        string root = Program.ResourceRoot(@"C:\client 资源𠀋\");
        foreach (var site in Sites)
        {
            check(Matches(site, site.Signature, BitConverter.GetBytes(1L)), $"Music {site.Name} 完整原call、后邻签名和IAT");
            byte[] wrong = (byte[])site.Signature.Clone(); wrong[7] ^= 1;
            check(!Matches(site, wrong, BitConverter.GetBytes(1L)), $"Music {site.Name} 后邻变化被拒绝");
            wrong = (byte[])site.Signature.Clone(); wrong[0] = 0xE8;
            check(!Matches(site, wrong, BitConverter.GetBytes(1L)), $"Music {site.Name} 已补丁原call被拒绝");
            check(!Matches(site, site.Signature, new byte[8]) && !Matches(site, null, BitConverter.GetBytes(1L)), $"Music {site.Name} 空IAT/读取失败被拒绝");
            byte[] payload = Payload(site, 0x20000000, 0x7FFA00000000, root);
            int offset = (Convert.FromHexString(site.Stub).Length + 15) & ~15;
            check(BitConverter.ToInt32(payload, offset) == root.Length && Encoding.Unicode.GetString(payload[(offset + 4)..]) == root + "\0", $"Music {site.Name} 固定UTF16根与代理对长度");
            check(payload.AsSpan().IndexOf(BitConverter.GetBytes(0x7FFA00000000L + site.Iat)) >= 0, $"Music {site.Name} 动态原IAT槽绑定");
            if (site.Name == "ansi") check(payload.AsSpan().IndexOf(BitConverter.GetBytes(0x7FFA00000000L + WideIat)) >= 0, "Music ANSI改写使用动态Wide IAT槽");
            refuses(() => Payload(site, 0, 1, @"C:\client"), $"Music {site.Name} 缺少绝对目录尾分隔符被拒绝");
        }
        var module = new Native.ModuleEntry { Name = "fmodex64.dll", Path = @"C:\client\fmodex64.dll", Base = new IntPtr(0x7FFA00000000L), BaseSize = 0x200000 };
        check(ModuleMatches(module, @"c:\CLIENT\fmodex64.dll"), "FMOD完整路径和映像范围匹配");
        check(!ModuleMatches(module, @"C:\other\fmodex64.dll"), "同名FMOD其它目录被拒绝");
        module.BaseSize = 0x100;
        check(!ModuleMatches(module, @"C:\client\fmodex64.dll"), "FMOD入口和IAT越出映像被拒绝");
        using (var handle = new NativeHandle())
        {
            var target = new OwnedProcess(new Identity(1, 0, 1, @"C:\client\DNF.exe"), handle, null);
            check(!target.Patched, "无补丁客户端未就绪");
            target.NpkPatched = true;
            check(!target.Patched, "仅NPK完成不足以就绪");
            target.NpkPatched = false; target.MusicPatched = true;
            check(!target.Patched, "仅Music完成不足以就绪");
            target.NpkPatched = true;
            check(!target.Patched, "NPK和Music完成但音效未完成时不能就绪");
            target.SoundPatched = true;
            check(!target.Patched, "资源全部完成但经验兼容未完成时不能就绪");
            target.ExperiencePatched = true;
            check(target.Patched, "贴图、音乐和音效全部完成才就绪");
            target.MusicPatched = false;
            check(!target.Patched, "音效与贴图完成仍不能跳过音乐");
        }
        foreach (string fault in new[] { "none", "second-write", "restore-protection", "rollback-write", "bad-signature" })
        {
            int first = Sites[0].Call, length = Sites.Max(site => site.Call + site.Signature.Length) - first;
            byte[] memory = new byte[length];
            foreach (var site in Sites) site.Signature.CopyTo(memory, site.Call - first);
            if (fault == "bad-signature") memory[7] ^= 1;
            byte[][] patches = Sites.Select((site, i) => NpkCompatibility.RelativeCall(site.Call, site.Call + 0x10000 + i * 0x1000)).ToArray();
            int writes = 0, protects = 0;
            uint protection = 0x20;
            TransactionFailure? failed = null;
            bool invalid = false;
            try
            {
                InstallCalls(patches,
                    (_, value) =>
                    {
                        protects++;
                        if (fault == "restore-protection" && protects == 2) throw new IOException("simulated restore failure");
                        uint previous = protection; protection = value; return previous;
                    },
                    (site, bytes) =>
                    {
                        writes++;
                        if ((fault is "second-write" or "rollback-write") && writes == 2)
                        {
                            bytes[..3].CopyTo(memory, site.Call - first);
                            throw new IOException("simulated partial second write");
                        }
                        if (fault == "rollback-write" && writes == 3) throw new IOException("simulated rollback failure");
                        bytes.CopyTo(memory, site.Call - first);
                    },
                    _ => { },
                    site => memory[(site.Call - first)..(site.Call - first + site.Signature.Length)]);
            }
            catch (TransactionFailure error) { failed = error; }
            catch (InvalidDataException) { invalid = true; }
            switch (fault)
            {
                case "none":
                    check(failed is null && !invalid && writes == 2 && protection == 0x20, "Music事务双入口成功并恢复页面保护");
                    check(Sites.Select((site, i) => memory.AsSpan(site.Call - first, site.Signature.Length).SequenceEqual(ExpectedWindow(site, patches))).All(x => x), "Music最终签名含重叠窗口中的ANSI改写");
                    break;
                case "bad-signature":
                    check(invalid && writes == 0 && protects == 0, "Music原签名不符时事务零修改");
                    break;
                case "rollback-write":
                    check(failed is { KeepCode: true }, "Music回滚失败必须保留可能被引用代码且不就绪");
                    break;
                default:
                    check(failed is { KeepCode: false } && protection == 0x20 && Sites.All(site => memory.AsSpan(site.Call - first, site.Signature.Length).SequenceEqual(site.Signature)), $"Music {fault} 故障恢复两个原始call和页面保护");
                    break;
            }
        }
    }
}
