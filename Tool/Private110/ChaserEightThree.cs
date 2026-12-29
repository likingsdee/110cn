// Program only. The C8.2 MP resource stays in place on install and rollback.
using System;
using System.IO;
using System.Windows.Forms;

internal static class ChaserEightThree
{
    const string Title = "战斗法师  ·  C8.3 空球强压独立测试";

    internal static PrecenciaSix.Copy Open(string directory)
    {
        PrecenciaTrial.Closed(Path.Combine(directory, "DNF.exe"));
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf != ChaserEightTwo.FromSeven && pvf != ChaserEightTwo.FromSix)
            throw new InvalidDataException("需要 C8.2 耗蓝对照版（642B7941 或 4450E894）或本工具安装的 C8.3。");
        return new PrecenciaSix.Copy(directory, ChaserPress.Apply, ".bm-before-C83", null,
            0, PrecenciaSeven.Upgrade, pvf, null, ChaserWindows.Apply, ChaserRevision.Apply,
            ChaserEightTwo.Upgrade);
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 C8.2 耗蓝对照版或 C8.3 测试副本中的 DNF.exe",
                Filter = "测试客户端|DNF.exe", FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                if (!String.Equals(Path.GetFileName(picker.FileName), "DNF.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var copy = Open(dir);
                string mode = copy.Restore ? "还原 C8.2" : "安装 C8.3";
                string info = dir + "\r\n当前 EXE=" + copy.Current.Substring(0, 8) +
                    "\r\n仅切换测试程序，保留 PVF=" + copy.ScriptId(false) + "。";
                if (MessageBox.Show(mode + "？\r\n" + info, Title, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
                string result = copy.Switch(false);
                MessageBox.Show(mode + "成功。\r\nEXE=" + result.Substring(0, 8) +
                    "  PVF=" + copy.ScriptId(false) + "\r\n" + dir, Title);
                return 0;
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
    }
}
