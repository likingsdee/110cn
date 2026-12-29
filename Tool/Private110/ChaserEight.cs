// Offline, reversible C7 -> C8 test. Neither branch connects to a server.
using System;
using System.IO;
using System.Windows.Forms;

internal static class ChaserEight
{
    const string Title = "战斗法师  ·  C8 超级炫纹独立测试";
    internal const string FromSix = "009A5E5B075667152B4AEEE8F0F8A523E2954DBFFA36F917602060D34C8C5DE7";
    internal const string FromSeven = "6DC9D24249F9037AF460A1828DBABB5243376C7D951CEB991FAA15AAFDD77036";

    internal static PrecenciaSix.Copy Open(string directory)
    {
        PrecenciaTrial.Closed(Path.Combine(directory, "DNF.exe"));
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf == PrecenciaSix.Visual || pvf == FromSix)
            return new PrecenciaSix.Copy(directory, ChaserWindows.Apply, ".bm-before-C8", FromSix,
                473829765, PrecenciaSeven.Upgrade, PrecenciaSix.Visual, "c6");
        if (pvf == PrecenciaSeven.Visual || pvf == FromSeven)
            return new PrecenciaSix.Copy(directory, ChaserWindows.Apply, ".bm-before-C8", FromSeven,
                473829733, PrecenciaSeven.Upgrade, PrecenciaSeven.Visual, "c7");
        throw new InvalidDataException("需要独立 C7 副本（资源 42ED264E 或 78D20C5A）或由本工具安装的 C8。");
    }

    [STAThread]
    static int Main()
    {
        return Run(Open, Title, "C7", "C8", "用原炫纹融合键测试", "测试新名称、炫纹快捷键与发射冷却");
    }

    internal static int Run(Func<string, PrecenciaSix.Copy> open, string title, string original,
                            string version, string programNote, string resourceNote)
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 " + original + " 或 " + version + " 测试副本中的 DNF.exe", Filter = "测试客户端|DNF.exe",
                FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                if (!String.Equals(Path.GetFileName(picker.FileName), "DNF.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var copy = open(dir);
                bool full = copy.HasVisual;
                if (!copy.Restore)
                {
                    var choice = MessageBox.Show("测试服已同步 " + version + " 的 Script.pvf（" + copy.ScriptId(true) + "）吗？\r\n\r\n" +
                        "否　只换程序，沿用 " + copy.ScriptId(false) + "，" + programNote + "\r\n" +
                        "是　同步更新本地资源，" + resourceNote + "\r\n取消　退出",
                        title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    if (choice == DialogResult.Cancel) return 1;
                    full = choice == DialogResult.Yes;
                }
                string mode = copy.Restore ? "还原 " + original : full ? "安装 " + version + " 程序和配套资源" : "仅安装 " + version + " 程序";
                string server = copy.ScriptId(!copy.Restore && full);
                string info = dir + "\r\n" + (full ? "DNF.exe 和 Script.pvf" : "仅 DNF.exe") +
                    "\r\n请配套测试服 PVF=" + server + "\r\n当前 EXE=" + copy.Current.Substring(0, 8);
                if (MessageBox.Show(mode + "？\r\n" + info, title, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
                string result = copy.Switch(full);
                MessageBox.Show(mode + "成功。请配套测试服 PVF=" + server + "。\r\nEXE=" + result.Substring(0, 8) +
                    "\r\n" + dir, title);
                return 0;
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
    }
}
