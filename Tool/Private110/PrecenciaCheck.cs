// Standalone .NET Framework checker. Reads local files only. No game memory or network access.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class PrecenciaCheck
{
    const string Probe = "135CF9EDA14350E6A5F3831912E680E15D0C0295C4BE052BE5B95BE752315504";
    const string Attack = "F1C0133CB18509D123FA5FA364232A70D5A8B3D8AF381C1E246FF9A2FC15E680";
    const string BasePvf = "F0232478C2AF55B383D36BDD9C960D4F0A30C4E5AA6FA872A154968DF16B7B1E";
    static readonly string[] VerifiedBuilds = {
        "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
        "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
        "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB"
    };
    const string Side = "BBA291F6C68E759599C6D0B07D7A31C2CC72694AE1188C7D33A61EAC7E70FF40";
    const string Title = "太古化身  ·  B 组核对";

    static string Hash(string path, ref DateTime latest)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new IOException("缺少 " + file.Name + "，请确认选择的是客户端根目录。");
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                          1024 * 1024, FileOptions.SequentialScan))
        using (var sha = SHA256.Create())
        {
            var result = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            if (file.LastWriteTimeUtc > latest) latest = file.LastWriteTimeUtc;
            if (file.CreationTimeUtc > latest) latest = file.CreationTimeUtc;
            return result;
        }
    }

    internal static int Classify(string pvf, string exe, string side, string mode, out string summary, out string note)
    {
        string pack = pvf == Probe ? "B" : pvf == Attack ? "A" : pvf == BasePvf ? "BASE" : "OTHER";
        string build = VerifiedBuilds.Contains(exe) ? exe.Substring(0, 8) : "OTHER";
        summary = "BM397   PVF=" + pack + "   EXE=" + build + "   SK=" + (side == Side ? "OK" : "OTHER") + "   MODE=" + mode;
        if (pack != "B")
        {
            note = "该目录里的 Script.pvf 与本轮 B 包不一致。请核实所选副本，先不要用这组结果判断技能机制。";
            return 2;
        }
        if (build == "OTHER" || side != Side)
        {
            note = "B 包一致，程序或配套文件与已核对的样本不同。请保留第一行结果。";
            return 3;
        }
        if (mode != "RUN")
        {
            note = mode == "CHANGED" ? "文件晚于游戏启动时间。请完全退出客户端，重新启动副本后再核对。"
                : "磁盘文件匹配 B 组。请只启动一个测试客户端，在角色进图后重新打开核对工具。";
            return 4;
        }
        note = "运行目录的文件匹配 B 组。无法从磁盘证明客户端已采用技能条件。";
        return 0;
    }

    static string ImagePath(Process game)
    {
        try { return game.MainModule.FileName; }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool batch = args.Length == 2 && args[0] == "--check";
        Process[] games = new Process[0];
        try
        {
            games = Process.GetProcessesByName("DNF");
            string running = games.Length == 1 ? ImagePath(games[0]) : null;
            string dir = batch ? args[1] : args.FirstOrDefault();
            if (dir == null && running != null) dir = Path.GetDirectoryName(running);
            if (dir == null)
            {
                using (var picker = new FolderBrowserDialog())
                {
                    picker.Description = "请选择实际测试的客户端目录（含 DNF.exe、Script.pvf 和 sk.dat）。";
                    picker.ShowNewFolderButton = false;
                    if (picker.ShowDialog() != DialogResult.OK) return 1;
                    dir = picker.SelectedPath;
                }
            }
            dir = Path.GetFullPath(dir);
            string path = Path.Combine(dir, "DNF.exe");
            DateTime latest = DateTime.MinValue;
            string pack = Hash(Path.Combine(dir, "Script.pvf"), ref latest);
            string exe = Hash(path, ref latest);
            string sk = Hash(Path.Combine(dir, "sk.dat"), ref latest);
            string mode = games.Length == 0 ? "FILES" : games.Length > 1 ? "MULTI" : "OTHER";
            if (running != null && String.Equals(path, running, StringComparison.OrdinalIgnoreCase))
            {
                var game = games[0];
                mode = game.HasExited ? "EXITED" : latest > game.StartTime.ToUniversalTime() ? "CHANGED" : "RUN";
            }
            string line, note;
            int result = Classify(pack, exe, sk, mode, out line, out note);
            if (batch) Console.WriteLine(line);
            else MessageBox.Show(line + "\r\n\r\n" + note + "\r\n\r\n仅需反馈第一行。下面的本机路径无需发送。\r\n" + dir,
                                 Title, MessageBoxButtons.OK, result == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return result;
        }
        catch (Exception e)
        {
            if (batch) Console.Error.WriteLine(e.Message);
            else MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        finally { foreach (var p in games) p.Dispose(); }
    }
}
