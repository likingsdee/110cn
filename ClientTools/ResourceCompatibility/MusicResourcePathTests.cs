internal static class MusicResourcePathTests
{
    internal static void Run(Action<bool,string> check)
    {
        string root = Directory.CreateTempSubdirectory("DNF Music 中文 ").FullName;
        string source = Path.Combine(root, "Music");
        string working = Path.Combine(root, "AntiCheatExpert", "InGame", "x64");
        string alias = Path.Combine(working, "Music");
        var logs = new List<string>();
        try
        {
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "sample.ogg"), "first");
            check(MusicResourcePath.Prepare(root, logs.Add).Mode == "client-root", "根目录模式");
            Directory.CreateDirectory(working);
            MusicResourcePath.Prepare(root, logs.Add);
            check(File.ReadAllText(Path.Combine(alias, "sample.ogg")) == "first", "备用工作目录可读取音乐");
            File.WriteAllText(Path.Combine(source, "sample.ogg"), "updated");
            check(MusicResourcePath.Prepare(root, logs.Add).Mode == "existing-link" &&
                File.ReadAllText(Path.Combine(alias, "sample.ogg")) == "updated", "重启复用且资源更新可见");
            Directory.Delete(alias);
            Directory.CreateDirectory(alias);
            File.WriteAllText(Path.Combine(alias, "preserve"), "user data");
            try { MusicResourcePath.Prepare(root, logs.Add); throw new InvalidOperationException("误接受冲突目录"); }
            catch (IOException) { }
            check(File.ReadAllText(Path.Combine(alias, "preserve")) == "user data" &&
                logs[^1].Contains("MUSIC_PATH_ERROR stage=inspect-alias"), "保留冲突目录并记录阶段和路径");
            Directory.Delete(source, true);
            try { MusicResourcePath.Prepare(root, logs.Add); throw new InvalidOperationException("误接受缺少资源"); }
            catch (IOException) { }
            check(logs[^1].Contains("stage=validate-source"), "缺少源目录有独立诊断");
        }
        finally
        {
            if (new DirectoryInfo(alias).LinkTarget is not null) Directory.Delete(alias);
            Directory.Delete(root, true);
        }
    }
}
