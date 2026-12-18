internal static class ResourcePathOwnershipSelfTests
{
    private sealed class ResourceStages
    {
        internal bool Npk;
        internal bool Music;
        internal readonly List<string> Calls = [];
    }

    internal static void Run(Action<bool, string> check)
    {
        const string project = @"C:\project with spaces";
        check(Program.BuildDelegateArguments(project, true, false).SequenceEqual(new[] { "--project", project, "--server-verified" }),
            "旧固定配对不向代理发送新增资源参数且带空格路径保持独立参数");
        check(Program.BuildDelegateArguments(project, true, true).SequenceEqual(new[] { "--project", project, "--server-verified", "--resource-paths-external" }),
            "源码配对传入外部管理参数并保留既有服务器就绪参数");
        check(Program.BuildDelegateArguments(project, false, true).SequenceEqual(new[] { "--project", project, "--resource-paths-external" }),
            "资源管理模式不能隐式跳过代理的服务器检查");
        bool external = ResourcePathOwnership.DefaultExternallyManaged;
        check(!external, "未指定资源外部管理参数时保持独立安装模式");
        check(ResourcePathOwnership.ExternalArgument == "--resource-paths-external", "源码配对资源owner参数使用固定完整拼写");
        foreach (string argument in new[] { "--resource-paths", "--RESOURCE-PATHS-EXTERNAL", "--resource-paths-external=true", "--resource-paths-external-extra", " --resource-paths-external", "--resource-paths-external " })
            check(!ResourcePathOwnership.TryConsumeArgument(argument, ref external) && !external,
                "相近或非精确资源owner参数不能改变模式：" + argument);
        check(ResourcePathOwnership.TryConsumeArgument("--resource-paths-external", ref external) && external,
            "精确外部管理参数由生产解析合同识别");
        check(!ResourcePathOwnership.TryConsumeArgument("--server-verified", ref external) && external,
            "其它阶段参数不被资源owner消费且不重置已选择模式");

        (bool External, bool Npk, bool Music, bool Ready)[] readiness = [
            (false, false, false, false), (false, true, false, false),
            (false, false, true, false), (false, true, true, true),
            (true, false, false, true), (true, true, false, true),
            (true, false, true, true), (true, true, true, true)
        ];
        foreach (var row in readiness)
            check(ResourcePathOwnership.IsReady(row.External, row.Npk, row.Music) == row.Ready,
                $"Launcher资源阶段矩阵 external={row.External} npk={row.Npk} music={row.Music}");

        var standalone = new ResourceStages();
        ResourcePathOwnership.TryInstall(false, standalone,
            target => { target.Calls.Add("npk"); target.Npk = true; },
            target => { target.Calls.Add("music"); });
        check(standalone.Calls.SequenceEqual(new[] { "npk", "music" }) && standalone.Npk && !standalone.Music &&
            !ResourcePathOwnership.IsReady(false, standalone.Npk, standalone.Music),
            "独立模式真实调用两个安装阶段且Music等待不能提前就绪");
        standalone.Calls.Clear();
        ResourcePathOwnership.TryInstall(false, standalone,
            target => target.Calls.Add("npk"),
            target => { target.Calls.Add("music"); target.Music = true; });
        check(standalone.Calls.SequenceEqual(new[] { "npk", "music" }) &&
            ResourcePathOwnership.IsReady(false, standalone.Npk, standalone.Music),
            "独立模式下一轮完成Music后才越过资源阶段且安装顺序保持");

        var delegated = new ResourceStages();
        ResourcePathOwnership.TryInstall(external, delegated,
            target => { target.Calls.Add("npk"); target.Npk = true; },
            target => { target.Calls.Add("music"); target.Music = true; });
        check(delegated.Calls.Count == 0 && !delegated.Npk && !delegated.Music &&
            ResourcePathOwnership.IsReady(external, delegated.Npk, delegated.Music),
            "外部管理模式零调用零伪造已安装状态且Launcher只越过自身资源阶段");

        var failed = new ResourceStages();
        var failure = new IOException("simulated NPK installation failure");
        bool propagated = false;
        try
        {
            ResourcePathOwnership.TryInstall(false, failed,
                target => { target.Calls.Add("npk"); throw failure; },
                target => { target.Calls.Add("music"); target.Music = true; });
        }
        catch (IOException error) { propagated = ReferenceEquals(error, failure); }
        check(propagated && failed.Calls.SequenceEqual(new[] { "npk" }) &&
            !ResourcePathOwnership.IsReady(false, failed.Npk, failed.Music),
            "独立模式NPK安装异常原样传播且阻止Music阶段与就绪");
    }
}
