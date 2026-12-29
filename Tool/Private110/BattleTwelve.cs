// Offline patch for the two known test snapshots. No game files are shipped.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class BattleTwelve
{
    const string Title = "战斗法师 · C12 本地整合候选";
    const string C101 = "9F00C6E8E535C9E9D7C6C87B1BC6016BECEA662141D976F0888434A2531ED1E1";
    const string C11 = "188F8BA4119E99B7B75C4146188656A48BB7DC431575D8383D3AB3245534AC51";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    readonly string dir, exe, pvf, backup, previous;
    internal readonly bool Restore;
    internal readonly string Current;

    static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidDataException(error);
    }

    void Verify()
    {
        PrecenciaTrial.Closed(exe);
        foreach (string folder in new[] {dir, Path.Combine(dir, "ImagePacks2")})
            Require((File.GetAttributes(folder) & FileAttributes.ReparsePoint)==0,
                    "请选择独立测试副本，目录不能是链接。");
        Require(!Directory.Exists(backup), "备份路径被占用。");
        Require(PrecenciaTrial.Hash(Path.Combine(dir, PrecenciaResources.Images))==PrecenciaResources.TrialImages &&
                PrecenciaTrial.Hash(Path.Combine(dir, "sk.dat"))==PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(Path.Combine(dir, @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
                "需要 C10.1 的两份图包和配套数据。");
        Require(PrecenciaTrial.Hash(exe)==Current, "测试程序已变化，请重新核对。");
    }

    internal BattleTwelve(string directory)
    {
        dir = Path.GetFullPath(directory);
        exe = Path.Combine(dir, "DNF.exe");
        pvf = Path.Combine(dir, PrecenciaResources.Script);
        backup = pvf + ".bm-before-C12";
        PrecenciaTrial.Closed(exe);
        string seen = PrecenciaTrial.Hash(pvf);
        Restore = seen==C12Data.Hash;
        previous = Restore ? PrecenciaTrial.Hash(backup) : seen;
        Require(previous==C101 || previous==C11, "只接受 C10.1 或 C11 的独立测试副本。");
        if (File.Exists(backup))
            Require(PrecenciaTrial.Hash(backup)==previous, "备份来源不同，未替换任何文件。");
        Current = PrecenciaTrial.Hash(exe);
        Verify();
        string source = exe + ".bm-before-C101";
        Require((File.GetAttributes(source)&FileAttributes.ReparsePoint)==0, "C10 程序备份不能是链接。");
        using (var reference = new MemoryStream(File.ReadAllBytes(source)))
        using (var sha = SHA256.Create())
        {
            BattleTenOne.Upgrade(reference);
            reference.Position = 0;
            Require(BitConverter.ToString(sha.ComputeHash(reference)).Replace("-", "")==Current,
                    "与 C10.1 备份链不一致。请保留全部原始文件和备份。");
        }
    }

    internal string Destination { get { return Restore ? previous : C12Data.Hash; } }

    internal void Switch()
    {
        Verify();
        var change = new PrecenciaResources.Change(pvf, backup, previous, C12Data.Hash,
                         previous==C11 ? "from11" : "from101", C12Data.Length);
        PrecenciaResources.Apply(new[] {change}, null, Restore, Verify);
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var dlg = new OpenFileDialog {
                Title="选择 C10.1 或 C11 独立测试副本中的 DNF.exe",
                Filter="测试客户端|DNF.exe", FileName="DNF.exe", RestoreDirectory=true })
            {
                if (dlg.ShowDialog()!=DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(dlg.FileName),"DNF.exe",StringComparison.OrdinalIgnoreCase),
                        "请选择 DNF.exe。");
                var app = new BattleTwelve(Path.GetDirectoryName(dlg.FileName));
                string original = app.previous==C11 ? "C11" : "C10.1";
                string task = app.Restore ? "还原 "+original : "从 "+original+" 安装 C12 整合候选";
                string msg = task+"？\r\n"+app.dir+"\r\n\r\n仅切换 Script.pvf，保留程序和图包。"
                    +"\r\n仅供独立 PvE 测试。请等测试服同步 "+app.Destination.Substring(0,8)+" 后再登录。";
                if (MessageBox.Show(msg,Title,MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                app.Switch();
                MessageBox.Show(task+"成功。\r\nEXE="+app.Current.Substring(0,8)+
                                "   PVF="+app.Destination.Substring(0,8),Title);
                return 0;
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 2;
        }
    }
}
