using System.Text;

internal static class SelfTests
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException("纯自测失败：" + name); count++; }
        void Refuses(Action action, string name)
        {
            bool refused = false;
            try { action(); } catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException) { refused = true; }
            Check(refused, name);
        }
        ResourcePathOwnershipSelfTests.Run(Check);
        SourcePairSelfTests.Run(Check, Refuses);
        DiscoveryIdentitySelfTests.Run(Check, Refuses);
        var delegateIdentity = new Identity(10, 1, 1000, @"C:\project\DNF100Launcher.exe");
        var bootstrap = new Identity(20, 10, 1100, @"C:\client\DNF.exe");
        var game = new Identity(30, 20, 1200, @"C:\client\DNF.exe");
        Check(Ownership.IsChild(bootstrap, delegateIdentity, 0), "启动器的直接子进程");
        Check(Ownership.IsChild(game, bootstrap, 0), "bootstrap 的游戏后代");
        Check(!Ownership.IsChild(game, delegateIdentity, 0), "仅时间较新不足以证明归属");
        Check(!Ownership.IsChild(bootstrap with { Created = 999 }, delegateIdentity, 0), "已有客户端被拒绝");
        Check(!Ownership.IsChild(bootstrap with { ParentPid = 11 }, delegateIdentity, 0), "其它父进程被拒绝");
        Check(!Ownership.IsChild(bootstrap with { Created = 1500 }, delegateIdentity, 1400), "父进程退出后 PID 重用被拒绝");
        Check(Ownership.IsChild(bootstrap, delegateIdentity, 1400), "保留父句柄允许合法父进程先退出");
        Check(!Ownership.IsChild(delegateIdentity, delegateIdentity, 0), "自指进程不归属自身");
        Check(Ownership.IsClient(game, @"C:\client\DNF.exe"), "完整客户端路径匹配");
        Check(Ownership.IsClient(game, @"c:\CLIENT\dnf.EXE"), "Windows 路径大小写");
        Check(!Ownership.IsClient(game, @"C:\other\DNF.exe"), "同名其它目录客户端被拒绝");
        Check(!Ownership.IsClient(game with { Image = @"C:\client\tool.exe" }, @"C:\client\tool.exe"), "错误可执行文件名被拒绝");
        int pathReads = 0;
        Check(Ownership.VerifyTrackedIdentity(delegateIdentity, false, () => (10, 1000, 1400),
            () => { pathReads++; throw new System.ComponentModel.Win32Exception(31); }) == 1400 && pathReads == 0,
            "已退出且相同 PID/创建时间的持有句柄无需查询失效路径");
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, true, () => (10, 1000, 1400),
            () => delegateIdentity.Image), "要求存活时已退出进程仍被拒绝");
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, false, () => (11, 1000, 1400),
            () => delegateIdentity.Image), "已退出进程的 PID 不符仍被拒绝");
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, false, () => (10, 1001, 1400),
            () => delegateIdentity.Image), "已退出进程的创建时间不符仍被拒绝");
        int lifetimeReads = 0;
        Check(Ownership.VerifyTrackedIdentity(delegateIdentity, false,
            () => ++lifetimeReads == 1 ? (10, 1000, 0) : (10, 1000, 1400),
            () => throw new System.ComponentModel.Win32Exception(31)) == 1400 && lifetimeReads == 2,
            "路径查询期间正常退出须再次复核 PID/创建时间后收口");
        lifetimeReads = 0;
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, true,
            () => ++lifetimeReads == 1 ? (10, 1000, 0) : (10, 1000, 1400),
            () => throw new System.ComponentModel.Win32Exception(31)), "路径查询期间退出的修改目标仍被拒绝");
        var queryFailure = new System.ComponentModel.Win32Exception(31);
        bool liveFailurePreserved = false;
        try { Ownership.VerifyTrackedIdentity(delegateIdentity, false, () => (10, 1000, 0), () => throw queryFailure); }
        catch (System.ComponentModel.Win32Exception error) { liveFailurePreserved = ReferenceEquals(error, queryFailure); }
        Check(liveFailurePreserved, "存活进程路径查询失败保留原始错误且不使用缓存");
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, false, () => (10, 1000, 0),
            () => @"C:\other\DNF100Launcher.exe"), "存活进程完整路径变化仍被拒绝");
        Check(Ownership.VerifyTrackedIdentity(delegateIdentity, true, () => (10, 1000, 0),
            () => delegateIdentity.Image) == 0, "存活身份 PID/创建时间/完整路径全部匹配才通过");
        lifetimeReads = 0;
        Refuses(() => Ownership.VerifyTrackedIdentity(delegateIdentity, false,
            () => ++lifetimeReads == 1 ? (10, 1000, 0) : (10, 1001, 1400),
            () => throw new System.ComponentModel.Win32Exception(31)), "退出竞态中创建时间变化不允许缓存回退");
        lifetimeReads = 0;
        Check(Ownership.VerifyTrackedIdentity(delegateIdentity, false,
            () => ++lifetimeReads == 1 ? (10, 1000, 0) : (10, 1000, 1400),
            () => delegateIdentity.Image) == 1400, "路径查询成功后发生正常退出使用最终退出时间");
        long patchExit = 0;
        int npkCalls = 0, musicCalls = 0;
        long VerifyPatchExit() => Ownership.VerifyTrackedIdentity(bootstrap, false,
            () => (bootstrap.Pid, bootstrap.Created, patchExit), () => bootstrap.Image);
        Check(!Program.TryPatchLiveTarget(VerifyPatchExit,
            () => { npkCalls++; patchExit = 1400; }, () => { musicCalls++; }) && npkCalls == 1 && musicCalls == 0,
            "NPK等待后bootstrap退出不再尝试Music且不阻止存活后代");
        Check(Ownership.IsChild(game, bootstrap, patchExit), "补丁阶段退出的bootstrap仍能证明已创建游戏的归属");
        npkCalls = musicCalls = 0;
        Check(!Program.TryPatchLiveTarget(VerifyPatchExit,
            () => { npkCalls++; }, () => { musicCalls++; }) && npkCalls == 0 && musicCalls == 0,
            "补丁前持有句柄确认退出时零安装");
        patchExit = 0;
        Check(!Program.TryPatchLiveTarget(VerifyPatchExit, () => { },
            () => { patchExit = 1400; throw new InvalidDataException("simulated Music entry exit"); }),
            "Music严格入口验证期间退出经精确身份复核后继续监控");
        patchExit = 0;
        Check(!Program.TryPatchLiveTarget(VerifyPatchExit,
            () => { patchExit = 1400; throw new IOException("simulated NPK exit"); },
            () => { musicCalls++; }) && musicCalls == 0,
            "NPK阶段退出经精确身份复核后跳过Music");
        patchExit = 0;
        var installationFailure = new IOException("simulated live installation failure");
        bool liveInstallationFailurePreserved = false;
        try { Program.TryPatchLiveTarget(VerifyPatchExit, () => { }, () => throw installationFailure); }
        catch (IOException error) { liveInstallationFailurePreserved = ReferenceEquals(error, installationFailure); }
        Check(liveInstallationFailurePreserved, "活进程安装或事务异常原样传播");
        patchExit = 0;
        int exitRechecks = 0;
        bool driftingTargetAttempted = false;
        Refuses(() => Program.TryPatchLiveTarget(
            () => Ownership.VerifyTrackedIdentity(bootstrap, false,
                () => ++exitRechecks <= 2 ? (bootstrap.Pid, bootstrap.Created, 0) : (bootstrap.Pid, bootstrap.Created + 1, 1400),
                () => bootstrap.Image),
            () => { driftingTargetAttempted = true; throw installationFailure; }, () => { }), "安装异常后的退出复核创建时间漂移仍被拒绝");
        Check(driftingTargetAttempted, "创建时间漂移回归实际覆盖安装异常后的退出复核");
        int invalidIdentityInstalls = 0;
        Refuses(() => Program.TryPatchLiveTarget(
            () => Ownership.VerifyTrackedIdentity(bootstrap, false,
                () => (bootstrap.Pid + 1, bootstrap.Created, 1400), () => bootstrap.Image),
            () => { invalidIdentityInstalls++; }, () => { invalidIdentityInstalls++; }),
            "已退出但PID不符不能成为补丁阶段跳过理由");
        Check(invalidIdentityInstalls == 0, "退出身份错误时拒绝且零安装");
        Check(!Program.TryPatchLiveTarget(VerifyPatchExit, () => { }, () => { patchExit = 1400; }),
            "Music返回后退出由最终身份复核排除当前活跃集合");
        patchExit = 0;
        npkCalls = musicCalls = 0;
        Check(Program.TryPatchLiveTarget(VerifyPatchExit,
            () => { npkCalls++; }, () => { musicCalls++; }) && npkCalls == 1 && musicCalls == 1,
            "持续存活目标依次执行NPK和Music并完成最终身份复核");
        Check(NpkCompatibility.Matches(NpkCompatibility.Signature, BitConverter.GetBytes(1L)), "严格完整签名与非空 IAT");
        var wrong = (byte[])NpkCompatibility.Signature.Clone(); wrong[7] ^= 1;
        Check(!NpkCompatibility.Matches(wrong, BitConverter.GetBytes(1L)), "后邻签名漂移被拒绝");
        wrong = (byte[])NpkCompatibility.Signature.Clone(); wrong[0] = 0xE8;
        Check(!NpkCompatibility.Matches(wrong, BitConverter.GetBytes(1L)), "原始 call 被改写时拒绝");
        Check(!NpkCompatibility.Matches(NpkCompatibility.Signature, new byte[8]), "空 IAT 被拒绝");
        Check(!NpkCompatibility.Matches(null, BitConverter.GetBytes(1L)), "读取失败被拒绝");
        byte[] call = NpkCompatibility.RelativeCall(0x1000, 0x2000);
        Check(call[0] == 0xE8 && call[5] == 0x90 && 0x1000L + 5 + BitConverter.ToInt32(call, 1) == 0x2000, "6 字节相对 call 正确");
        Refuses(() => NpkCompatibility.RelativeCall(0, (long)int.MaxValue + 6), "远距 rel32 越界被拒绝");
        Refuses(() => Program.ResourceRoot("relative"), "相对资源目录被拒绝");
        Refuses(() => Program.ResourceRoot("C:\\" + new string('a', 510)), "超长资源根被拒绝");
        string root = Program.ResourceRoot(@"C:\client 资源\");
        Check(root == "C:\\client 资源\\", "绝对路径固定且保留中文");
        Check(Program.ResourceRoot(@"C:\") == @"C:\", "驱动器根无重复分隔符");
        byte[] payload = NpkCompatibility.Payload(0x20000000, 0x140000000, root);
        int offset = (Convert.FromHexString(NpkAbsolutePathStub.Code).Length + 15) & ~15;
        Check(BitConverter.ToInt32(payload, offset) == root.Length, "UTF-16 前缀长度正确");
        Check(Encoding.Unicode.GetString(payload[(offset + 4)..]) == root + "\0", "不可变绝对前缀内容正确");
        Check(payload.AsSpan().IndexOf(BitConverter.GetBytes(0x140000000L + NpkCompatibility.NpkCreateFileIat)) >= 0, "绑定实时 IAT 槽而非缓存其目标");
        MusicSelfTests.Run(Check, Refuses);
        MusicResourcePathTests.Run(Check);
        SoundSelfTests.Run(Check, Refuses);
        ExperienceSelfTests.Run(Check, Refuses);
        Refuses(() => NpkCompatibility.Bind(new byte[8], 0x1111111111111111, 1), "缺失 stub 标记被拒绝");
        Refuses(() => Program.Parse(["--client-dir", "relative", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p"]), "CLI 非绝对路径被拒绝");
        Refuses(() => Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\c\DNF.exe", "--project", @"C:\p"]), "委托 DNF.exe 被拒绝");
        Refuses(() => Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p", "--unknown"]), "未知开关被拒绝");
        Refuses(() => Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p", "--check-only", "--check-only"]), "重复开关被拒绝");
        var parsed = Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p", "--check-only", "--server-verified"]);
        Check(parsed.CheckOnly && parsed.ServerVerified, "CLI 检查与已验证服务端开关");
        var cloud = Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p",
            "--cloud-verified", "DNF100.Cloud.test", "--cloud-nonce", new string('A', 64)]);
        Check(cloud.CloudPipe == "DNF100.Cloud.test" && cloud.CloudNonce == new string('A', 64), "CLI 云服就绪交接完整保留");
        Refuses(() => Program.Parse(["--client-dir", @"C:\c", "--delegate-launcher", @"C:\p\launcher.exe", "--project", @"C:\p",
            "--cloud-verified", "DNF100.Cloud.test"]), "CLI 缺少云服随机校验参数被拒绝");
        Check(Program.BuildDelegateArguments(@"C:\p", false, true, cloud.CloudPipe, cloud.CloudNonce).SequenceEqual(
            new[] { "--project", @"C:\p", "--resource-paths-external", "--cloud-verified", "DNF100.Cloud.test", "--cloud-nonce", new string('A', 64) }),
            "云服交接转发且资源兼容保持外层唯一所有权");
        Console.WriteLine($"SELF_TEST_OK {count}/{count}；包含临时目录音乐文件读回验证，未启动游戏。");
        return 0;
    }
}
