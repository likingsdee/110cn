// Caller owns the transaction. Existing native audio stays in place.
using System;
using System.IO;

internal static class Battle362Sound
{
    const string Effect = "sounds_char_wizard_effect.npk";
    const string Voice = "sounds_char_wizard.npk";
    const string Stage = "4ED85262C53EF79CC083B5B592C8B1B2E247A0E03BAED26BA78D38BAD0CBD3AA";
    const string Full = "02239B6AA2950314F76C01B15AC7F0CD1884DAFA201AC5ED0A41293C580FD54C";
    const string Trial = "C66E12747D05C61AAA0199283C9597648459628CB2167E610D3CD57FDC4668C6";
    const string Backup = ".bm-before-Final362";

    static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static string Registered(string[] manifest, int slot, string name)
    {
        string row = manifest[slot];
        Check(row.Length == 130+name.Length && row[64]==' ' &&
              row.EndsWith(" "+name,StringComparison.OrdinalIgnoreCase), "Stage 声音清单不匹配。");
        return row.Substring(65,64);
    }

    internal static PrecenciaResources.Change Prepare(string dir,bool restore)
    {
        string folder=Path.Combine(dir,"SoundPacks");
        string record=Path.Combine(dir,"DNF.exe.bm-before-Stage.sha256");
        Check((File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0 &&
              (File.GetAttributes(record)&FileAttributes.ReparsePoint)==0,
              "请使用独立测试副本的声音目录及清单。");
        string[] manifest=File.ReadAllLines(record);
        Check(manifest.Length==7 && manifest[0]=="BM-Stage 1","缺少 Stage 声音清单。");
        Check(Registered(manifest,3,"audio.xml")==PrecenciaTrial.Hash(Path.Combine(dir,"audio.xml")) &&
              Registered(manifest,4,Voice)==PrecenciaTrial.Hash(Path.Combine(folder,Voice)),
              "声音配置或语音包已变化。为保留现有配音，已停止切换。");
        string path=Path.Combine(folder,Effect), original=Registered(manifest,5,Effect);
        string current=PrecenciaTrial.Hash(path);
        if (original==Full || original==Trial)
        {
            Check(current==original,"三觉声音包与原清单不一致。");
            return null;
        }
        Check(original==Stage && current==(restore?Trial:Stage),
              "女法师音效包不匹配，已保留当前文件。");
        if (restore || File.Exists(path+Backup))
            Check(PrecenciaTrial.Hash(path+Backup)==Stage,"音效还原点不匹配。");
        return new PrecenciaResources.Change(path,path+Backup,Stage,Trial,"effect362",18428658);
    }
}
