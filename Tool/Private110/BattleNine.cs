// Test copies upgraded through C8.3 with the C7 visual branch.
using System;
using System.IO;

internal static class BattleNine
{
#if MODEL
    internal const string Resource = "EB5263AAFF52784D6F6F020032BC699FE9B12BC1C1C31CD443E85BA37A1D8C69";
    const int Size = 473829627;
    const string Version = "C9M";
    const string Note = "测试 C9 技能及太古化身新站姿，移动和出招仍用原动作";
#else
    internal const string Resource = "078B6B6836BE066D2003F3B5D3C1A46179E6A459DF4D9DB84B82A44C3B949072";
    const int Size = 473829563;
    const string Version = "C9";
    const string Note = "测试煌龙降临合并伤害、技能名称与说明";
#endif

    internal static PrecenciaSix.Copy Open(string directory)
    {
        PrecenciaTrial.Closed(Path.Combine(directory, "DNF.exe"));
        string pvf = PrecenciaTrial.Hash(Path.Combine(directory, PrecenciaResources.Script));
        if (pvf != ChaserEightTwo.FromSeven && pvf != Resource)
            throw new InvalidDataException("需要 C8.3 测试副本（642B7941）或由此工具安装的 " + Version + "。");
        return new PrecenciaSix.Copy(directory, BattleNineWindows.Apply, ".bm-before-" + Version, Resource,
            Size, PrecenciaSeven.Upgrade, ChaserEightTwo.FromSeven, "c9",
            ChaserWindows.Apply, ChaserRevision.Apply, ChaserEightTwo.Upgrade, ChaserPress.Apply);
    }

    [STAThread]
    static int Main()
    {
        return ChaserEight.Run(Open, "战斗法师  ·  " + Version + " 兼容测试", "C8.3", Version,
            "只测程序，保留原终结伤害、旧名称和原站姿", Note);
    }
}
