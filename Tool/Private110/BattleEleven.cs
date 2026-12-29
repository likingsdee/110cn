// Single-resource switch for a C10.1 test copy. Never replace the executable or either image pack.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class BattleEleven
{
    const string Title = "战斗法师 · C11 太古化身动作测试";
    const string Input = "9F00C6E8E535C9E9D7C6C87B1BC6016BECEA662141D976F0888434A2531ED1E1";
    const string Output = "188F8BA4119E99B7B75C4146188656A48BB7DC431575D8383D3AB3245534AC51";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    const string Backup = ".bm-before-C11";
    readonly string dir, exe, pvf;
    internal bool Restore { get; private set; }
    internal string Current { get; private set; }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    void Verify()
    {
        PrecenciaTrial.Closed(exe);
        string[] parts = { exe, pvf, exe + ".bm-before-C101", Path.Combine(dir, "ImagePacks2"),
            Path.Combine(dir, PrecenciaResources.Images), Path.Combine(dir, "sk.dat"),
            Path.Combine(dir, @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK") };
        foreach (string part in parts)
            Require((File.GetAttributes(part) & FileAttributes.ReparsePoint) == 0, "请使用独立测试副本。");
        Require(!Directory.Exists(pvf + Backup), "备份路径被占用。");
        if (File.Exists(pvf + Backup))
            Require((File.GetAttributes(pvf + Backup) & FileAttributes.ReparsePoint) == 0, "备份路径异常。");
        Require(PrecenciaTrial.Hash(parts[4]) == PrecenciaResources.TrialImages &&
                PrecenciaTrial.Hash(parts[5]) == PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(parts[6]) == Advent, "需要 C10.1 已安装的两份图包和配套文件。");
        Require(PrecenciaTrial.Hash(exe) == Current, "测试程序已发生变化。");
    }

    internal static BattleEleven Open(string directory)
    {
        return new BattleEleven(Path.GetFullPath(directory));
    }

    BattleEleven(string directory)
    {
        dir = directory;
        exe = Path.Combine(dir, "DNF.exe");
        pvf = Path.Combine(dir, PrecenciaResources.Script);
        PrecenciaTrial.Closed(exe);
        string seen = PrecenciaTrial.Hash(pvf);
        Require(seen == Input || seen == Output, "请先安装完整的 C10.1 版本，资源应为 9F00C6E8。");
        Restore = seen == Output;
        Current = PrecenciaTrial.Hash(exe);
        Verify();
        // Derive the expected EXE from this installation's own C10 backup in memory.
        using (var reference = new MemoryStream(File.ReadAllBytes(exe + ".bm-before-C101")))
        using (var sha = SHA256.Create())
        {
            BattleTenOne.Upgrade(reference);
            reference.Position = 0;
            Require(BitConverter.ToString(sha.ComputeHash(reference)).Replace("-", "") == Current,
                    "当前程序与原 C10.1 安装记录不一致，请保留备份。");
        }
    }

    internal string Switch()
    {
        Verify();
        var change = new PrecenciaResources.Change(pvf, pvf + Backup, Input, Output, "c11", 473835272);
        PrecenciaResources.Apply(new[] { change }, null, Restore, Verify);
        return Restore ? Input : Output;
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择已安装 C10.1 的独立测试目录中的 DNF.exe",
                Filter = "测试客户端|DNF.exe", FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(picker.FileName), "DNF.exe",
                        StringComparison.OrdinalIgnoreCase), "请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var app = Open(dir);
                string task = app.Restore ? "还原 C10.1" : "安装 C11";
                string id = (app.Restore ? Input : Output).Substring(0, 8);
                string question = task + "？\r\n" + dir + "\r\n\r\n仅切换 Script.pvf，保留程序和图包。"
                    + "\r\n请等测试服同步 PVF=" + id + " 后再登录。工具不会连接服务器。";
                if (MessageBox.Show(question, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
                string result = app.Switch();
                MessageBox.Show(task + "成功。\r\nEXE=" + app.Current.Substring(0, 8)
                    + "   PVF=" + result.Substring(0, 8), Title);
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
