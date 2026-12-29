// Offline C6 visual <-> C7 test switch. Reuse the existing verified backup chain.
using System;
using System.IO;
using System.Windows.Forms;

internal static class PrecenciaSeven
{
    const string Title = "战斗法师  ·  C7 独立测试";
    internal const string Visual = "78D20C5A0D196180C60600C78115064F97AA3D83274AE6D2693586C3F65E0788";

    internal static void Expect(Stream stream, long offset, string hex)
    {
        stream.Position = offset;
        for (int i = 0; i < hex.Length; i += 2)
            if (stream.ReadByte() != Convert.ToByte(hex.Substring(i, 2), 16))
                throw new InvalidDataException("技能处理代码不匹配。");
    }

    internal static void Upgrade(Stream stream)
    {
        // The verified source setter is a leaf that leaves RCX pointing at the same buffer.
        // Reuse it after LEA RDX,[RSP+68], freeing the redundant LEA RCX for one more state.
        Expect(stream, 0x40134e0, "48895118c7412000000000c3");
        Expect(stream, 0x1685b6a, "488d0d173be109e86ad99802488d542468");
        // 397 zero event only. Cumulative tests: 61, 61+42=103, 103+71=174, 174+7=181.
        // The last comparison, fall-through write, calls and all exit logic stay in place.
        Expect(stream, 0x1685bac, "83f907740b89901cfe00009285c07515");
        PrecenciaTrial.WriteWindow(stream, 0x1685b7b,
            "488d0d063be109e869d7980231ed4889f94531c0e857569e028b54246885d275158b88bc41000083e93d741583e9717410",
            "6690e86ed7980231ed4889f94531c0e85c569e028b54246885d2751a8b88bc41000083e93d741a83e92a741583e9477410");
    }

    internal static PrecenciaSix.Copy Open(string directory)
    {
        return new PrecenciaSix.Copy(directory, Upgrade, ".bm-before-C7", Visual, 473829205);
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var picker = new OpenFileDialog {
                Title = "选择独立 C6 光效版或 C7 副本中的 DNF.exe", Filter = "测试客户端|DNF.exe",
                FileName = "DNF.exe", RestoreDirectory = true })
            {
                if (picker.ShowDialog() != DialogResult.OK) return 1;
                if (!String.Equals(Path.GetFileName(picker.FileName), "DNF.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 DNF.exe。");
                string dir = Path.GetDirectoryName(picker.FileName);
                var copy = Open(dir);
                bool visual = copy.HasVisual;
                if (!copy.Restore)
                {
                    var choice = MessageBox.Show("测试服已换成 C7 光效资源（78D20C5A）吗？\r\n\r\n" +
                        "否　只修使徒之舞，配 C6 光效服（42ED264E）\r\n" +
                        "是　同时测试去重影，须配 C7 光效服\r\n取消　退出",
                        Title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    if (choice == DialogResult.Cancel) return 1;
                    visual = choice == DialogResult.Yes;
                }
                string mode = copy.Restore ? "还原 C6 光效版" : visual ? "安装 C7 动作和去重影候选" : "仅安装 C7 动作";
                string server = !copy.Restore && visual ? "C7 光效服（78D20C5A）" : "C6 光效服（42ED264E）";
                string info = dir + "\r\n" + (visual ? "DNF.exe 和 Script.pvf" : "仅 DNF.exe") +
                    "\r\n请配套 " + server + "\r\n当前 EXE=" + copy.Current.Substring(0, 8);
                if (MessageBox.Show(mode + "？\r\n" + info, Title, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 1;
                string result = copy.Switch(visual);
                MessageBox.Show(mode + "成功。请配套 " + server + "。\r\nEXE=" + result.Substring(0, 8) +
                    "\r\n" + dir, Title);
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
