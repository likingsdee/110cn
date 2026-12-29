// Windows x64, .NET Framework. Offline B <-> C5 switch. C1 through C4 are accepted for upgrade or recovery.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class PrecenciaTrial
{
    const string Title = "战斗法师  ·  太古化身整合测试  C5";
    internal const string Side = "BBA291F6C68E759599C6D0B07D7A31C2CC72694AE1188C7D33A61EAC7E70FF40";
    internal const string Original = "DNF.exe.bm112-before-C1"; // Preserve existing B backups.
    internal static readonly Dictionary<string, string> Builds = new Dictionary<string, string> {
        { "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
          "EF927DE7EEA19FF76BCBB6C612B2487FEF51E5302F2D2B32A00AF256A290CEA5" },
        { "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
          "C5E8345A888A0EEE70D009ECE35F3DFCB797E325FB6914048C86285822FF82F1" },
        { "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
          "37FBAD131C10902D618FF2A322C7ADF8C0A17018FC133CD9878A54E79F788596" },
        { "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
          "E5759FD8D2582A73DF9068A2913F80CC89EF09AA0C07B97C3234FCC80FE8F68F" }
    };
    static readonly Dictionary<string, string> C4Builds = new Dictionary<string, string> {
        { "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
          "3863728DFA09A2F6A71F86E24E7F496555382D1459FBBDBD538169D656CEC4E8" },
        { "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
          "A3DBC60CD9C8AAC32489BFC6356B2C8DE80C7CAF84FF5D31E2787ECE9F0864A4" },
        { "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
          "D3AC55DAB02367FC84EEAF7329044236DACA14B2819A0377ED37FA7849BF6705" },
        { "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
          "66F120A3D9B8D3ED85A00DD12071B1D5EF633280A4DAB56178D46D9AC009F235" }
    };
    static readonly Dictionary<string, string> C3Builds = new Dictionary<string, string> {
        { "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
          "C21B9D38842C3E040E0BBD70C516DB7D4B5D477B729A62EEE7795D380F0913EA" },
        { "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
          "6F2AA8C10BAF8D1BC511DFE2080643D3639784C50096134FCC42D130021FF305" },
        { "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
          "6DD1516D3DBF4FDFFFAFCF9C34DA6BAAD07ED5C630B12392CC412EE475D66E1E" },
        { "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
          "8DE51BA3922702E5B231D800D3579BCDDA1CE6F64D3110A725FE96D21D4B7E5B" }
    };
    static readonly Dictionary<string, string> C2Builds = new Dictionary<string, string> {
        { "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
          "84B1B238FF6DB74B3E8D90E4F64DC21F3FBBA7F03799E7779D5B982E86356AC2" },
        { "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
          "41A8A2D441D9987B371BC60970733BA77C597DC5D96DE6A613B97D3047BDC1BF" },
        { "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
          "0EBB371D006BCE5177175A07D918E862EF7C4FE65D2976DE630B0BAE364E2599" },
        { "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
          "C70B572B001CED5DEE7053AFA049D7781FF65540E44D8C6D975487680A671535" }
    };
    static readonly Dictionary<string, string> Legacy = new Dictionary<string, string> {
        { "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
          "B832E9518C152D0C34ED7FCF165F6E79CF7434153B4B94E8C4B15B1C41A111C6" },
        { "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
          "6880B0E0F6E875B209106B2931897FED79CA86B632806DC160BC8E1C7F9ED03A" },
        { "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
          "96D151D98E4173D2F9372C8DAD27CE00C038C476D2872A923B967C15782925C7" },
        { "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
          "0961D81CCB3B8D96DF6B5A92EFCC149FB1895F2F61E3F82BFF291E78E4CD6CFC" }
    };

    static bool IsLegacy(string digest)
    {
        return Legacy.ContainsValue(digest) || C2Builds.ContainsValue(digest) ||
               C3Builds.ContainsValue(digest) || C4Builds.ContainsValue(digest);
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    internal static string Hash(string path)
    {
        var file = new FileInfo(path);
        Require(file.Exists, "缺少 " + file.Name);
        Require((file.Attributes & FileAttributes.ReparsePoint) == 0, file.Name + " 不能是链接。");
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    internal static void Closed(string path)
    {
        foreach (string name in new[] { "DNF", "DNF110CloudLauncher" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            using (process)
            {
                if (process.HasExited) continue;
                if (name != "DNF" || String.Equals(process.MainModule.FileName, path,
                                                   StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请先退出测试游戏和登录器，再切换。");
            }
        }
    }

    static void CheckResources(string dir)
    {
        Require(Hash(Path.Combine(dir, "Script.pvf")) == PrecenciaResources.BaseScript, "需要测试服的 B 版 Script.pvf。");
        Require(Hash(Path.Combine(dir, "sk.dat")) == Side, "sk.dat 与 B 版不匹配。");
    }

    static string VerifiedBackup(string backup, string digest)
    {
        string source = Hash(backup);
        string target;
        Require((Builds.TryGetValue(source, out target) && target == digest) ||
                (C4Builds.TryGetValue(source, out target) && target == digest) ||
                (C3Builds.TryGetValue(source, out target) && target == digest) ||
                (C2Builds.TryGetValue(source, out target) && target == digest) ||
                (Legacy.TryGetValue(source, out target) && target == digest), "备份与当前程序不配套，未切换。");
        return source;
    }

    internal static string Inspect(string dir, out bool restore)
    {
        string path = Path.Combine(dir, "DNF.exe");
        Closed(path);
        string digest = Hash(path);
        restore = Builds.ContainsValue(digest);
        bool legacy = IsLegacy(digest);
        Require(restore || legacy || Builds.ContainsKey(digest),
                "未登记的客户端，未切换。请反馈 EXE=" + digest);
        string backup = Path.Combine(dir, Original);
        if (restore || legacy)
        {
            VerifiedBackup(backup, digest);
        }
        else
        {
            CheckResources(dir);
            Require(!File.Exists(backup) || Hash(backup) == digest, "已有不同的备份，已保留。");
        }
        return digest;
    }

    internal static void WriteWindow(Stream stream, long offset, string expected, string replacement)
    {
        Require(expected.Length == replacement.Length, "范围错误。");
        stream.Position = offset;
        for (int i = 0; i < expected.Length; i += 2)
            Require(stream.ReadByte() == Convert.ToByte(expected.Substring(i, 2), 16), "输入片段不匹配。");
        stream.Position = offset;
        for (int i = 0; i < replacement.Length; i += 2)
            stream.WriteByte(Convert.ToByte(replacement.Substring(i, 2), 16));
    }

    internal static string Switch(string dir, string seen, bool restoreLegacy = false)
    {
        bool restore;
        Require(Inspect(dir, out restore) == seen, "文件已变动，请重新核对。");
        string path = Path.Combine(dir, "DNF.exe");
        string backup = Path.Combine(dir, Original);
        bool legacy = IsLegacy(seen);
        Require(!restoreLegacy || legacy, "待恢复的版本已经变化。");
        if (restore || restoreLegacy)
        {
            string old = VerifiedBackup(backup, seen);
            if (restore)
                PrecenciaResources.Switch(dir, old, seen, null, true, delegate { Closed(path); });
            else
                File.Replace(backup, path, null);
            Require(Hash(path) == old, "恢复后校验异常，请勿启动。");
            return old;
        }

        if (legacy) CheckResources(dir);
        string baseline = legacy ? VerifiedBackup(backup, seen) : seen;
        string temp = Path.Combine(dir, ".bm112-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                owned = true;
                using (var source = File.OpenRead(legacy ? backup : path)) source.CopyTo(stream);
                // Reuse the guarded owner read (+68/+70, -30) twice with R8 zero.
                // After validation, unsigned state-56 outside [0,127] selects unused bit 0.
                // The embedded bitset selects 57,60,61,62,103,105,140,174,181.
                // Ordinary casts retain the initialized vector and the original 182 request.
                WriteWindow(stream, 0x16844f2, "488b416833f64885c0740b3970087406488b4170eb03488bc6488d48d04885c0480f44ce",
                            "31f64531c0e8ef6c9e024889c1eb158b9bec48ffff83eb3883fb7f0f47dee9d100000090");
                WriteWindow(stream, 0x168452a, "488b47684885c0740b3970087406488b4770eb03488bc6488d48d04885c0480f44ce",
                            "4889f94531c0e8b66c9e024889c1eb12720000000080020000001000000040209090");
                WriteWindow(stream, 0x16845e0, "0f57c0f30f7f45d80f57c9f30f7f4de8b910000000",
                            "e91cffffff900f57c00f1145d80f1145e88d4e1090");
                WriteWindow(stream, 0x1684609, "897510488b55e8483b55f074098932488345e804eb0d4c8d4510488d4dd8",
                            "0fa31d2affffff90730d488bcf4c8bc7e8421c0000eb32488bd64c8d4008");
                // Only the new call passes the skill itself instead of a vector. Use the original
                // event tail and epilogue. The common no-op at 0x147650 takes no stack argument.
                WriteWindow(stream, 0x1686284, "0fb684240001000088442420e8bb13acfe",
                            "4533f6483bde0f8407060000e8bb13acfe");
                // 112 update: preserve standard vector handling. Only the form timer passes the actor twice.
                WriteWindow(stream, 0x4fa6baa,
                            "498b4808498b4010482bc148c1f8024885c00f84ec1300008b0141898424f8290100498b042441beffffffff458bce41b801000000410fb6d0498bcc",
                            "4183ceff4531ff4939c80f84b4030000498b5008498b40104829d048c1f8020f84df1300008b028981f8290100488b01458bce418d57014189d09090");
                // On a fresh form loop bind the motion once. Subsequent ticks poll the original timer.
                WriteWindow(stream, 0x4fa6f44,
                            "bb76010000418b8424bc2a010085c0750e41c78424bc2a010001000000eb2a83f801751341c78424bc2a010002000000bbb1010000eb1283f802750d4589bc24bc2a0100bbb2010000",
                            "bb76010000498d8c24bc2a01008b0183f8027735740b85c0740383c33bffc0eb0531c083c33c8901eb1f80b9b82a01000074cd4881c1942a0100e87d8e9600e92610000031c0ebf790");
                // Reset the loop flag and index on human starts too, using the existing form reset.
                WriteWindow(stream, 0x4fa6dca,
                            "e9df110000",
                            "e98bffffff");
                // Do not count an effect pointer as a timer result on the binding tick.
                WriteWindow(stream, 0x4fa70c9,
                            "e9e00e0000",
                            "e9bafeffff");
                // Phase 1 with active form only. The actor clock is already in EAX.
                WriteWindow(stream, 0x4f7d7a4,
                            "8bd0498d8f942a0100e84e269900eb0c",
                            "89c24c89f94d89f8e8af93020090eb0c");
                stream.Flush(true);
            }
            string target = Builds[baseline];
            Require(Hash(temp) == target, "C5 生成校验失败，原文件未改。");
            Closed(path);
            Require(Hash(path) == seen, "客户端刚被替换，请重新核对。");
            if (!legacy && !File.Exists(backup)) File.Copy(path, backup, false);
            Require(Hash(backup) == baseline, "备份校验失败，未切换。");
            PrecenciaResources.Switch(dir, seen, target, temp, false, delegate {
                Closed(path);
                Require(Hash(backup) == baseline, "备份已变化。");
                Require(Hash(Path.Combine(dir, "sk.dat")) == Side, "sk.dat 已变化。");
            });
            Require(Hash(path) == target, "切换后校验异常，请勿启动。原文件保留在 " + Original);
            return target;
        }
        finally
        {
            if (owned) File.Delete(temp);
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "请选择已关闭的 B 组测试副本中的 DNF.exe（含 C1 至 C5）",
                Filter = "测试客户端|DNF.exe", FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(picker.FileName), "DNF.exe",
                                      StringComparison.OrdinalIgnoreCase), "请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                bool restore;
                string seen = Inspect(dir, out restore);
                bool legacy = IsLegacy(seen);
                string prompt = legacy ? "检测到旧试验版本。是否升级到 C5？将同步更新程序、PVF 和图包。\r\n是 = 升级到 C5\r\n否 = 只恢复原程序\r\n取消 = 不改文件"
                    : restore ? "当前是 C5。要恢复 B 组的程序、PVF 和图包吗？"
                    : "已核对 B 包和原程序。要备份程序、PVF 和图包并切换为 C5 吗？\r\n仅限测试副本，禁止用于日常客户端。";
                var choice = MessageBox.Show(prompt + "\r\n\r\n" + dir + "\r\nEXE=" + seen.Substring(0, 8),
                    Title, legacy ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    legacy ? MessageBoxDefaultButton.Button3 : MessageBoxDefaultButton.Button2);
                bool restoreLegacy = legacy && choice == DialogResult.No;
                if (choice != DialogResult.Yes && !restoreLegacy) return 1;
                string result = Switch(dir, seen, restoreLegacy);
                MessageBox.Show((restore || restoreLegacy ? "已恢复 B 组原程序。请核对测试服资源版本。" : "C5 已就绪。请用测试登录器指向刚才的目录。") +
                    "\r\nEXE=" + result.Substring(0, 8) + "\r\n" + dir, Title);
                return 0;
            }
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
    }
}
