// Offline, reversible upgrade of an installed C5 test copy. No game or network access.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;
using Change = PrecenciaResources.Change;

internal static class PrecenciaSix
{
    const string Title = "战斗法师  ·  C6 独立测试";
    internal const string Before = ".bm-before-C6";
    internal const string Visual = "42ED264E1BB7CA30C56827AD24A0E976689CF877815A521AB18ABC882056AD24";

    internal static void Upgrade(Stream stream)
    {
        // The C5 package supports four builds. Verify the additional shared helper before use.
        const string release = "40534883ec3048c7442420feffffff488bd9488b49084885c9743f488b5318482bd14883e2fc4881fa0010000072184883c2274c8b41f8492bc8488d41f84883f81f771c498bc8e8349e8f0533c04889430848894310488943184883c4305bc3";
        stream.Position = 0x154fc0;
        for (int i = 0; i < release.Length; i += 2)
            Require(stream.ReadByte() == Convert.ToByte(release.Substring(i, 2), 16), "动作参数释放函数版本不符。");
        // C5's unsigned 128-bit lookup now takes the checked state in EAX.
        PrecenciaTrial.WriteWindow(stream, 0x1684501,
            "8b9bec48ffff83eb3883fb7f0f47dee9d100000090",
            "8d58c883fb7f0f47dee9d800000090909090909090");
        // Select the optional command output for CheckSkillInput, then return to the same call.
        PrecenciaTrial.WriteWindow(stream, 0x168456b, "4c8bc38b5758", "e9ee00000090");
        // Reuse the original active-effect predicate (0x1685620). Only AFTER cast approval,
        // inspect state 35/99 and require source 68. RBX = actor + 0xf8d0. Map to an enabled
        // bit in the local lookup only. No state is written back to the actor.
        PrecenciaTrial.WriteWindow(stream, 0x168457f,
            "488b87600200004885c07422397008741d488b8f680200004885c97411488b01ff907801000084c00f8502010000",
            "4889f9e89910000084c07422e91f0100008b83ec48ffff83f823740583f863754283bbac3a0000447539b039eb35");
        PrecenciaTrial.WriteWindow(stream, 0x16845e0,
            "e91cffffff900f57c00f1145d80f1145e88d4e1090",
            "ebaee91affffff0f57c00f1145d80f1145e88d4e10");
        // Use native int-vector cleanup at 0x154fc0 and the original proxy release at 0x1684699.
        // The input path at 0x168465e leaves R8 null only for 60, 174 and 35/99 from skill 68.
        // Otherwise keep the actor's command vector. Re-read action state after cast approval.
        PrecenciaTrial.WriteWindow(stream, 0x1684653,
            "488b4de04885c9743d488b55f0482bd14883e2fc488bc14881fa0010000072154883c227488b49f8482bc14883c0f84883f81f7745e8b3a73c040f57c0f30f7f45e0488975f0",
            "488d4dd8e86409adfeeb3b4531c08b83ec48ffff83f83c741d3dae000000741683f823740583f863750983bbac3a00004474034c8bc38b5758e9e0feffff9090909090909090");
        // 397 payload 0 must not reset the shared phase at +fe1c for 61, 174 or 181.
        // The subtractions are cumulative (61 + 113 = 174, 174 + 7 = 181).
        // Keep the guarded owner lookup, original effect calls and all nonzero payloads.
        PrecenciaTrial.WriteWindow(stream, 0x1685b87,
            "488b476833ed4885c0740b3968087406488b4770eb03488bc5488d48d04885c0480f44cd8b542468e80c2d22038b44246885c07515",
            "31ed4889f94531c0e857569e028b54246885d275158b88bc41000083e93d741583e971741083f907740b89901cfe00009285c07515");
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static string Digest(byte[] bytes)
    {
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
    }

    internal sealed class Copy
    {
        readonly string exe, pvf, npk, side, original, c5, baseline, target;
        readonly string backup, oldScript, newScript, resource, c6, c7, c8, c81, c82;
        readonly long scriptLength;
        readonly bool fromSix;
        readonly byte[] candidate;
        internal readonly bool Restore, HasVisual;
        internal string Current { get { return Restore ? target : baseline; } }
        internal string ScriptId(bool full) { return (full ? newScript : oldScript).Substring(0, 8); }

        internal Copy(string dir)
            : this(dir, null, Before, Visual, 473829237) {}

        // Later builds always derive the executable from the authenticated backup chain.
        internal Copy(string dir, Action<Stream> next, string suffix, string visual, long size)
            : this(dir, next, suffix, visual, size, null,
                   next == null ? PrecenciaResources.TrialScript : Visual, "body") {}

        internal Copy(string dir, Action<Stream> next, string suffix, string visual, long size,
                      Action<Stream> previous, string input, string delta, Action<Stream> paired = null,
                      Action<Stream> revision = null, Action<Stream> secondRevision = null,
                      Action<Stream> thirdRevision = null)
        {
            fromSix = next != null;
            backup = suffix;
            oldScript = input;
            resource = delta;
            newScript = visual;
            scriptLength = size;
            exe = Path.Combine(dir, "DNF.exe");
            pvf = Path.Combine(dir, PrecenciaResources.Script);
            npk = Path.Combine(dir, PrecenciaResources.Images);
            side = Path.Combine(dir, "sk.dat");
            original = Path.Combine(dir, PrecenciaTrial.Original);
            PrecenciaTrial.Closed(exe);
            string seen = PrecenciaTrial.Hash(exe);
            Require(File.Exists(original) &&
                    PrecenciaTrial.Builds.TryGetValue(PrecenciaTrial.Hash(original), out c5),
                    "需要已安装 C5 并保留原程序备份的 B 组测试副本。");
            string source = fromSix || seen != c5 ? exe + Before : exe;
            Require(File.Exists(source), "缺少 C6 安装时的 C5 程序备份。");
            if (source != exe) Require(PrecenciaTrial.Hash(source) == c5, "C5 原程序不匹配。");
            // For each registered B build derive the complete C6 identity from its verified C5.
            candidate = File.ReadAllBytes(source);
            Require(Digest(candidate) == c5, "读取期间 C5 已改变。");
            using (var stream = new MemoryStream(candidate)) Upgrade(stream);
            if (previous != null)
            {
                c6 = Digest(candidate);
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C7") == c6, "需要 C7 安装时的 C6 程序备份。");
                using (var stream = new MemoryStream(candidate)) previous(stream);
                if (paired != null)
                {
                    c7 = Digest(candidate);
                    Require(PrecenciaTrial.Hash(exe + ".bm-before-C8") == c7, "需要 C8 安装时的 C7 程序备份。");
                    using (var stream = new MemoryStream(candidate)) paired(stream);
                }
            }
            if (revision != null)
            {
                Require(c7 != null, "缺少 C8 构建步骤。");
                c8 = Digest(candidate);
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C81") == c8, "需要 C8.1 安装时的 C8 程序备份。");
                using (var stream = new MemoryStream(candidate)) revision(stream);
            }
            if (secondRevision != null)
            {
                Require(c8 != null, "缺少 C8.1 构建步骤。");
                c81 = Digest(candidate);
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C82") == c81, "需要 C8.2 安装时的 C8.1 程序备份。");
                using (var stream = new MemoryStream(candidate)) secondRevision(stream);
            }
            if (thirdRevision != null)
            {
                Require(c81 != null, "缺少 C8.2 构建步骤。");
                c82 = Digest(candidate);
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C83") == c82, "需要 C8.3 安装时的 C8.2 程序备份。");
                using (var stream = new MemoryStream(candidate)) thirdRevision(stream);
            }
            baseline = fromSix ? Digest(candidate) : c5;
            if (fromSix)
                using (var stream = new MemoryStream(candidate)) next(stream);
            target = Digest(candidate);
            Restore = seen != baseline;
            Require(seen == Current, "程序与备份推算的版本不匹配，请保留备份。");
            HasVisual = Restore && newScript != null && PrecenciaTrial.Hash(pvf) == newScript;
            Verify(false);
        }

        void Verify(bool installing)
        {
            PrecenciaTrial.Closed(exe);
            Require((File.GetAttributes(Path.GetDirectoryName(npk)) & FileAttributes.ReparsePoint) == 0,
                    "请使用独立的 ImagePacks2 副本。");
            Require(PrecenciaTrial.Hash(side) == PrecenciaTrial.Side &&
                    PrecenciaTrial.Hash(npk) == PrecenciaResources.TrialImages, "需要 C5 的配套文件和图包。");
            if (!HasVisual || installing)
                Require(PrecenciaTrial.Hash(pvf) == (HasVisual ? newScript : oldScript),
                        "需要配套资源（" + ScriptId(HasVisual) + "）。请保留所有备份。");
            if (installing)
                Require(PrecenciaTrial.Builds[PrecenciaTrial.Hash(original)] == c5, "原始备份已改变。");
            if (fromSix && installing)
                Require(PrecenciaTrial.Hash(exe + Before) == c5, "C5 程序备份已改变。");
            if (c6 != null && installing)
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C7") == c6, "C6 程序备份已改变。");
            if (c7 != null && installing)
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C8") == c7, "C7 程序备份已改变。");
            if (c8 != null && installing)
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C81") == c8, "C8 程序备份已改变。");
            if (c81 != null && installing)
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C82") == c81, "C8.1 程序备份已改变。");
            if (c82 != null && installing)
                Require(PrecenciaTrial.Hash(exe + ".bm-before-C83") == c82, "C8.2 程序备份已改变。");
            if (installing || Restore || File.Exists(exe + backup))
                Require(PrecenciaTrial.Hash(exe + backup) == baseline, "程序回退备份不匹配。");
        }

        internal string Switch(bool visual)
        {
            Require(!visual || newScript != null, "此版本只切换测试程序。");
            Require(!Restore || HasVisual == visual, "恢复时应使用已安装的资源版本。");
            string temp = exe + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool owned = false;
            try
            {
                if (!Restore)
                {
                    PrecenciaTrial.Closed(exe);
                    Require(PrecenciaTrial.Hash(exe) == baseline, "选择后客户端已改变。");
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        owned = true;
                        output.Write(candidate, 0, candidate.Length);
                        output.Flush(true);
                    }
                    Require(PrecenciaTrial.Hash(temp) == target, "候选程序校验失败。");
                    if (!File.Exists(exe + backup)) File.Copy(exe, exe + backup, false);
                }
                var program = new Change(exe, exe + backup, baseline, target, null, 0);
                var changes = visual ? new[] {
                    new Change(pvf, pvf + backup, oldScript, newScript, resource, scriptLength),
                    program
                } : new[] { program };
                PrecenciaResources.Apply(changes, temp, Restore, delegate {
                    Verify(true);
                    PrecenciaTrial.Closed(exe);
                });
                return Restore ? baseline : target;
            }
            finally
            {
                if (owned) File.Delete(temp);
            }
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 C5 或 C6 测试副本中的 DNF.exe", Filter = "测试客户端|DNF.exe",
                FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(picker.FileName), "DNF.exe",
                                      StringComparison.OrdinalIgnoreCase), "请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var copy = new Copy(dir);
                bool visual = copy.HasVisual;
                if (!copy.Restore)
                {
                    var choice = MessageBox.Show("测试服已同步 C6 光效版 Script.pvf（42ED264E）吗？\r\n\r\n" +
                        "是　安装 C6 动作和光效，更新程序与 PVF\r\n否　安装 C6 动作，沿用 C5 测试服及资源\r\n取消　退出",
                        Title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
                    if (choice == DialogResult.Cancel) return 1;
                    visual = choice == DialogResult.Yes;
                }
                string mode = copy.Restore ? "恢复 C5" : visual ? "安装 C6 动作和光效" : "安装 C6 动作";
                string files = visual ? "DNF.exe 和 Script.pvf" : "仅 DNF.exe";
                string server = !copy.Restore && visual ? "C6 光效版（42ED264E）" : "C5（F30404FA）";
                if (MessageBox.Show(mode + "？\r\n" + dir + "\r\n" + files + "\r\n请配套测试服 " + server,
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes) return 1;
                string result = copy.Switch(visual);
                MessageBox.Show(mode + "成功。请配套测试服 " + server + "。\r\nEXE=" +
                    result.Substring(0, 8) + "\r\n" + dir, Title);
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
