// Only the paired C8 client. All comparisons use full digests.
using System;
using System.IO;

internal static class ChaserEightOne
{
    internal const string FromSix = "DB8A22ADA772796FCBD696FE519B3AEA741E9AE519EFA7C129A01EB0E89EE54A";
    internal const string FromSeven = "6AFCC8D929C48BD5DEB1BBEEA47F6D79B570258E30EF3CFCE339DF3310D3A46F";

    internal static PrecenciaSix.Copy Open(string directory)
    {
        PrecenciaTrial.Closed(Path.Combine(directory, "DNF.exe"));
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf == ChaserEight.FromSix || pvf == FromSix)
            return new PrecenciaSix.Copy(directory, ChaserRevision.Apply, ".bm-before-C81", FromSix,
                473829853, PrecenciaSeven.Upgrade, ChaserEight.FromSix, "c6", ChaserWindows.Apply);
        if (pvf == ChaserEight.FromSeven || pvf == FromSeven)
            return new PrecenciaSix.Copy(directory, ChaserRevision.Apply, ".bm-before-C81", FromSeven,
                473829821, PrecenciaSeven.Upgrade, ChaserEight.FromSeven, "c7", ChaserWindows.Apply);
        throw new InvalidDataException("请选择独立 C8 配套版（6DC9D242 或 009A5E5B）或本工具安装的 C8.1。");
    }

    [STAThread]
    static int Main()
    {
        return ChaserEight.Run(Open, "战斗法师  ·  C8.1 独立测试", "C8 配套版", "C8.1",
            "测补球与伤害，原技能说明不变", "同时更新超级炫纹中文说明");
    }
}
