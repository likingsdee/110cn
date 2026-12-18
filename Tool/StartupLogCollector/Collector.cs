using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal static class Collector
{
    static readonly string[] Names = { "texture-path-latest.log", "client-launcher-latest.log" };
    static readonly Regex Record = new Regex(@"^\d{4}-\d\d-\d\dT\S+\s+(?<event>\S+)");
    internal sealed class Session
    {
        internal string Id, Directory, State;
        internal DateTime Time;
        internal readonly Dictionary<string, byte[]> Logs = new Dictionary<string, byte[]>();
        internal readonly List<string> Notes = new List<string>();
    }

    // Read each file once, sharing with a running launcher. Keep the same
    // snapshot for classification and for the ZIP the player sends.
    static byte[] Snapshot(string path)
    {
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete))
        {
            // Failures are at the tail. Keep a bounded snapshot of oversized logs.
            input.Position = Math.Max(0, input.Length - 4 * 1024 * 1024);
            using (var output = new MemoryStream())
            {
                long left = input.Length - input.Position;
                byte[] buffer = new byte[16384];
                while (left > 0)
                {
                    int count = input.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                    left -= count;
                }
                return output.ToArray();
            }
        }
    }

    internal static Session Inspect(string directory)
    {
        var s = new Session { Id = Path.GetFileName(directory), Directory = directory, State = "未记录完成状态",
                              Time = System.IO.Directory.GetCreationTimeUtc(directory) };
        bool failed = false, ready = false;
        foreach (string name in Names)
        {
            string path = Path.Combine(directory, "runtime", "logs", name);
            try
            {
                byte[] data = Snapshot(path);
                s.Logs.Add(name, data);
                DateTime modified = File.GetLastWriteTimeUtc(path);
                if (modified > s.Time) s.Time = modified;
                if (new FileInfo(path).Length > data.Length) s.Notes.Add(name + " 仅收集末尾最多 4 MiB。");
                using (var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var match = Record.Match(line);
                        string evt = match.Groups["event"].Value;
                        if (evt == "ERROR" || evt == "ITEM_RAW_NATIVE_TIMEOUT") failed = true;
                        if (name == Names[0] && (evt == "RESOURCE_STARTUP_READY" || evt == "DELEGATE_EXIT_OK")) ready = true;
                    }
                }
            }
            catch (IOException e) { s.Notes.Add(name + " 未收集：" + e.Message); }
            catch (UnauthorizedAccessException e) { s.Notes.Add(name + " 未收集：" + e.Message); }
        }
        if (failed) s.State = "有失败记录";
        else if (ready) s.State = "启动成功";
        return s;
    }

    internal static Session Select(string root)
    {
        if (!Directory.Exists(root)) throw new IOException("当前 Windows 用户没有云服启动会话。请在出现报错的电脑上，用运行游戏的同一用户打开本工具。");
        // Retain only the two best candidates, even on PCs with many sessions.
        Session failure = null, incomplete = null;
        foreach (string path in Directory.EnumerateDirectories(root))
        {
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out id)) continue;
            Session s = Inspect(path);
            if (s.Logs.Count == 0 || s.State == "启动成功") continue;
            if (s.State == "有失败记录")
            {
                if (failure == null || s.Time > failure.Time) failure = s;
            }
            else if (incomplete == null || s.Time > incomplete.Time) incomplete = s;
        }
        return failure ?? incomplete;
    }

    internal static string Pack(Session s, string desktop)
    {
        if (s == null || s.Logs.Count == 0) throw new IOException("没有找到可收集的失败或未完成会话日志。请在报错后再次运行。");
        string label = s.State == "有失败记录" ? "启动失败" : (s.State == "启动成功" ? "启动成功" : "待确认");
        string name = "DNF100-" + label + "-" + s.Time.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                    + "-" + s.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip";
        string path = Path.Combine(desktop, name);
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    foreach (var log in s.Logs)
                        using (var stream = zip.CreateEntry(log.Key).Open()) stream.Write(log.Value, 0, log.Value.Length);
                    using (var summary = new StreamWriter(zip.CreateEntry("会话说明.txt").Open(), new UTF8Encoding(true)))
                    {
                        summary.WriteLine("会话 " + s.Id);
                        summary.WriteLine("时间 " + s.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                        summary.WriteLine("判断 " + s.State);
                        foreach (string note in s.Notes) summary.WriteLine(note);
                    }
                }
            }
            catch { output.Close(); File.Delete(path); throw; }
        }
        return path;
    }

    [STAThread]
    static int Main(string[] args)
    {
        const string title = "DNF100 启动日志收集";
        try
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HF100CloudLauncher", "sessions");
            Session s;
            if (args.Length == 0) s = Select(root);
            else
            {
                Guid id;
                string name = Path.GetFileName(args[0].TrimEnd('\\', '/'));
                if (args.Length != 1 || !Guid.TryParseExact(name, "N", out id)) throw new IOException("要指定某一次，请把弹窗路径里的会话文件夹拖到工具图标上。");
                s = Inspect(Path.Combine(root, name));
            }
            string result = Pack(s, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            MessageBox.Show("已打包到桌面，请把这个 ZIP 发给维护人员。\r\n\r\n" + Path.GetFileName(result)
                + "\r\n\r\n会话状态：" + s.State + "。请核对文件名中的时间或会话编号。", title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception e) { MessageBox.Show(e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning); return 1; }
    }
}
