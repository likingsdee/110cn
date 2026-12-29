// Only for a complete C10 lab installation. All changes are offline.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class BattleTenOne
{
    const string Title = "战斗法师  ·  C10.1 煌龙刀与精通对照测试";
    const string Input = "1CA7FA084EF7AFAE58C6544A71E346AF91708E09BE13FC496596838036A8CF4B";
    const string Output = "9F00C6E8E535C9E9D7C6C87B1BC6016BECEA662141D976F0888434A2531ED1E1";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    readonly PrecenciaSix.Copy copy;
    readonly string exe, pvf, pack;
    internal bool Restore { get { return copy.Restore; } }
    internal bool HasVisual { get { return copy.HasVisual; } }
    internal string Current { get { return copy.Current; } }

    internal static void Upgrade(Stream stream)
    {
        // Check the native rank reader, its actor context and the C10 max helper.
        PrecenciaSeven.Expect(stream, 0x48589e0, "48895c24184889742420574883ec204863f2488b");
        PrecenciaSeven.Expect(stream, 0x4858aaf, "ff90c01e00004885c07427ba01000000488bc8e8298c1c00");
        PrecenciaSeven.Expect(stream, 0x4858155, "8bb92057000083ff11");
        PrecenciaSeven.Expect(stream, 0x8a16420, "9053f84401000000");
        PrecenciaSeven.Expect(stream, 0x7467e72, "4883ec3848894c2420ba23000000");
        PrecenciaSeven.Expect(stream, 0x7467e9d, "3b4424280f4c4424284883c438c3");
        // See Plugins/BattleMage110/battle_ten_one.asm. The two direct reads
        // must be installed together with the mage dispatch entry.
        PrecenciaTrial.WriteWindow(stream, 0x7467e80, "ff90001e0000", "e85b0b3ffd90");
        PrecenciaTrial.WriteWindow(stream, 0x7467e97, "ff90001e0000", "e8440b3ffd90");
        PrecenciaTrial.WriteWindow(stream, 0x7467fc0,
            "909090909090909090909090909090909090909090909090909090909090909090909090",
            "8d42dd83f801771783b92057000003750e83b92c570000037505e993feffffe9fc093ffd");
        PrecenciaTrial.WriteWindow(stream, 0x8a15f10, "e089854401000000", "c07f464701000000");
    }

    static string Hash(Stream stream)
    {
        stream.Position = 0;
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    void ViaTen(Stream stream)
    {
        ChaserPress.Apply(stream);
        if (Hash(stream) != PrecenciaTrial.Hash(exe + ".bm-before-C10"))
            throw new InvalidDataException("C10 安装时保留的 C8.3 程序不匹配。");
        BattleTen.Upgrade(stream);
    }

    void Verify()
    {
        PrecenciaTrial.Closed(exe);
        if ((File.GetAttributes(pack) & FileAttributes.ReparsePoint) != 0 ||
            PrecenciaTrial.Hash(pack) != Advent)
            throw new InvalidDataException("未找到匹配的 C10 煌龙图包。");
        if (PrecenciaTrial.Hash(pvf + ".bm-before-C10") != ChaserEightTwo.FromSeven)
            throw new InvalidDataException("请保留 C10 安装时的 C8.3 资源备份。");
    }

    internal static BattleTenOne Open(string directory)
    {
        return new BattleTenOne(Path.GetFullPath(directory));
    }

    BattleTenOne(string dir)
    {
        exe = Path.Combine(dir, "DNF.exe");
        pvf = Path.Combine(dir, PrecenciaResources.Script);
        pack = Path.Combine(dir, @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK");
        PrecenciaTrial.Closed(exe);
        string seen = PrecenciaTrial.Hash(pvf);
        if (seen != Input && seen != Output)
            throw new InvalidDataException("请选择已安装 C10 或 C10.1 的独立测试副本。");
        Verify();
        copy = new PrecenciaSix.Copy(dir, Upgrade, ".bm-before-C101", Output,
            473830551, PrecenciaSeven.Upgrade, Input, "c101",
            ChaserWindows.Apply, ChaserRevision.Apply, ChaserEightTwo.Upgrade, ViaTen);
        if (Restore != HasVisual || Restore != (seen == Output))
            throw new InvalidDataException("程序与资源版本不同，请保留现场和备份。");
    }

    internal string Switch(bool full)
    {
        if (!full) throw new InvalidDataException("请配套更新 C10.1 的程序和资源。");
        Verify();
        return copy.Switch(true);
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 C10 测试副本中的 DNF.exe",
                Filter = "测试客户端|DNF.exe", FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                if (!String.Equals(Path.GetFileName(picker.FileName), "DNF.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var target = Open(dir);
                string pvf = target.copy.ScriptId(!target.Restore);
                string action = target.Restore ? "还原 C10" : "安装 C10.1";
                string message = action + "？\r\n" + dir + "\r\n\r\n同时切换程序和技能表，沿用 C10 图包。\r\n" +
                    "测试服需配套 PVF=" + pvf + "。工具不会修改服务器。\r\n当前 EXE=" + target.Current.Substring(0, 8);
                if (MessageBox.Show(message, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
                string result = target.Switch(true);
                MessageBox.Show(action + "成功。\r\nEXE=" + result.Substring(0, 8) + "   PVF=" + pvf, Title);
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
