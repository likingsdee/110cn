// Offline C8.1 -> C8.2 test. Keep refill and payment in the C8.1 cast path.
using System;
using System.IO;

internal static class ChaserEightTwo
{
    internal const string FromSix = "4450E894268E45DB36824555CA557038DAE340A190AFF67253D8FD2FFF16F7BF";
    internal const string FromSeven = "642B79411BB449E6E75FCA549DE43C14AD5A33826A2F9EFE7FCAA5498BCEA090";

    internal static void Upgrade(Stream stream)
    {
        // Only the battle mage branch, skill 10 followed by 10 + 113 = 123.
        PrecenciaSeven.Expect(stream, 0x49da6da, "448b38");
        PrecenciaSeven.Expect(stream, 0x49da723, "0f841c020000");
        PrecenciaSeven.Expect(stream, 0x49da945, "418bcf83e90a0f84b000000083e9710f8493000000");
        PrecenciaSeven.Expect(stream, 0x49daf9d, "32c0e9e4faffff");
        // Admit valid low counts to the remaining checks. Never spawn during a key query.
        PrecenciaTrial.WriteWindow(stream, 0x49da9ed,
            "498bcee84bd1580083f8027d1732c0e987000000",
            "498bcee84bd1580083f8007d1732c0e987000000");
        PrecenciaTrial.WriteWindow(stream, 0x49daa01,
            "498bcee837d1580085c00f8e8c050000",
            "498bcee837d1580085c00f8c8c050000");
    }

    internal static PrecenciaSix.Copy Open(string directory)
    {
        PrecenciaTrial.Closed(Path.Combine(directory, "DNF.exe"));
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf == ChaserEightOne.FromSix || pvf == FromSix)
            return new PrecenciaSix.Copy(directory, Upgrade, ".bm-before-C82", FromSix,
                473829849, PrecenciaSeven.Upgrade, ChaserEightOne.FromSix, "c6", ChaserWindows.Apply, ChaserRevision.Apply);
        if (pvf == ChaserEightOne.FromSeven || pvf == FromSeven)
            return new PrecenciaSix.Copy(directory, Upgrade, ".bm-before-C82", FromSeven,
                473829817, PrecenciaSeven.Upgrade, ChaserEightOne.FromSeven, "c7", ChaserWindows.Apply, ChaserRevision.Apply);
        throw new InvalidDataException("请选择独立 C8.1 说明版（6AFCC8D9 或 DB8A22AD）或本工具安装的 C8.2。");
    }

    [STAThread]
    static int Main()
    {
        return ChaserEight.Run(Open, "战斗法师  ·  C8.2 独立测试", "C8.1 说明版", "C8.2",
            "测试空球强压，沿用原蓝耗表", "同时测试炫纹本体快捷键零耗蓝");
    }
}
