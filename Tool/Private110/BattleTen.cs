// C8.3 -> C10. The new phase selection and matching motion slots are a single unit.
using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

internal sealed class BattleTen
{
    const string Title = "战斗法师  ·  C10 煌龙天临独立测试";
    const string Resource = "1CA7FA084EF7AFAE58C6544A71E346AF91708E09BE13FC496596838036A8CF4B";
    const string Images = @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK";
    const string ImageHash = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    readonly PrecenciaSix.Copy copy;
    readonly string exe, path, marker;
    internal bool Restore { get { return copy.Restore; } }
    internal bool HasVisual { get { return copy.HasVisual; } }
    internal string Current { get { return copy.Current; } }

    internal static void Upgrade(Stream stream)
    {
        BattleNineWindows.Apply(stream);
        PrecenciaSeven.Expect(stream, 0x4fa6d39, "753441b87501000041ff9130120000");
        PrecenciaSeven.Expect(stream, 0x4fa6d75, "41ff9130120000");
        PrecenciaSeven.Expect(stream, 0x4fa76d1, "41b83a000000");
        // Only the human phase-zero selection for 112. Leave shared motion 12 intact.
        PrecenciaTrial.WriteWindow(stream, 0x4fa6d6f, "41b80c000000", "41b839000000");
    }

    internal static BattleTen Open(string directory)
    {
        return new BattleTen(Path.GetFullPath(directory));
    }

    BattleTen(string directory)
    {
        exe = Path.Combine(directory, "DNF.exe");
        path = Path.Combine(directory, Images);
        marker = exe + ".bm-C10-added-effect";
        PrecenciaTrial.Closed(exe);
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf != ChaserEightTwo.FromSeven && pvf != Resource)
            throw new InvalidDataException("请先用原工具还原到 C8.3（642B7941），或选择已安装 C10 的测试副本。");
        copy = new PrecenciaSix.Copy(directory, Upgrade, ".bm-before-C10", Resource,
            473830685, PrecenciaSeven.Upgrade, ChaserEightTwo.FromSeven, "c10",
            ChaserWindows.Apply, ChaserRevision.Apply, ChaserEightTwo.Upgrade, ChaserPress.Apply);
        if (Restore != HasVisual || Restore != (pvf == Resource))
            throw new InvalidDataException("程序与资源版本不同，请保留现场和备份。");
        VerifyImages();
    }

    void VerifyImages()
    {
        if ((File.GetAttributes(Path.GetDirectoryName(path)) & FileAttributes.ReparsePoint) != 0 ||
            Directory.Exists(path) || Directory.Exists(marker))
            throw new IOException("请使用独立图包目录。");
        if (File.Exists(path) && ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            PrecenciaTrial.Hash(path) != ImageHash))
            throw new InvalidDataException("已存在不同的煌龙图包，原文件未改动。");
        if (File.Exists(marker) && ((File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0 ||
            new FileInfo(marker).Length != ImageHash.Length || File.ReadAllText(marker) != ImageHash))
            throw new InvalidDataException("图包安装标记异常，请保留备份。");
    }

    void RemoveOwnedImages()
    {
        VerifyImages();
        if (!File.Exists(marker)) return;
        if (File.Exists(path)) File.Delete(path);
        File.Delete(marker);
    }

    internal string Switch(bool full)
    {
        if (!full) throw new InvalidDataException("C10 必须同时切换动作和程序。");
        PrecenciaTrial.Closed(exe);
        VerifyImages();
        if (Restore)
        {
            string result = copy.Switch(true);
            RemoveOwnedImages();
            return result;
        }
        // Keep an existing, byte-identical image pack. Only a file installed
        // here receives a separate ownership receipt, outside ImagePacks2.
        if (File.Exists(path)) return copy.Switch(true);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool staged = false, added = false, recorded = false;
        try
        {
            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("advent"))
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = true;
                input.CopyTo(output);
                output.Flush(true);
            }
            if (PrecenciaTrial.Hash(tmp) != ImageHash) throw new InvalidDataException("煌龙图包校验失败。");
            PrecenciaTrial.Closed(exe);
            VerifyImages();
            File.Move(tmp, path);
            added = true;
            if (!File.Exists(marker))
            {
                using (var output = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    recorded = true;
                    byte[] bytes = System.Text.Encoding.ASCII.GetBytes(ImageHash);
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
            }
            return copy.Switch(true);
        }
        catch
        {
            if (added && File.Exists(path) && PrecenciaTrial.Hash(path) == ImageHash)
                File.Delete(path);
            if (recorded) File.Delete(marker);
            throw;
        }
        finally
        {
            if (staged && !added) File.Delete(tmp);
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 C8.3 或 C10 测试副本中的 DNF.exe",
                Filter = "测试客户端|DNF.exe", FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                if (!String.Equals(Path.GetFileName(picker.FileName), "DNF.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var target = Open(dir);
                string pvf = target.copy.ScriptId(!target.Restore);
                string action = target.Restore ? "还原 C8.3" : "安装 C10";
                string info = action + "？\r\n" + dir + "\r\n\r\n同时切换程序、技能表和配套特效。\r\n" +
                    "测试服需配套 PVF=" + pvf + "。工具不会修改服务器。\r\n当前 EXE=" + target.Current.Substring(0, 8);
                if (MessageBox.Show(info, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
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
