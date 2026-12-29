// Standalone switch for known, previously installed Battle Mage test copies.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class BattleThirteen
{
    const string Title = "战斗法师 · C13 独立测试";
    const string C101 = "9F00C6E8E535C9E9D7C6C87B1BC6016BECEA662141D976F0888434A2531ED1E1";
    const string C11 = "188F8BA4119E99B7B75C4146188656A48BB7DC431575D8383D3AB3245534AC51";
    const string C12 = "852C5251AAA812D89CB0A4B9EFE61FEACF324F1E093B7E1F3105E11DB0C2E2DC";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    const string Before = ".bm-before-C13";
    readonly string dir, exe, pvf, previous, baseline, target, from, resource;
    readonly byte[] candidate;
    readonly Action checkClosed;
    internal readonly bool Restore;
    internal readonly string Current;
    internal string Destination { get { return Restore ? previous : C13Data.Hash; } }
    internal string ProgramHash { get { return Restore ? baseline : target; } }

    static void Require(bool test, string msg)
    {
        if (!test) throw new InvalidDataException(msg);
    }

    static void CheckPath(string path)
    {
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,
                "测试目录、原文件和备份不能是链接。");
    }

    static string Hash(MemoryStream s)
    {
        s.Position=0;
        using (var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
    }

    void Verify()
    {
        checkClosed();
        foreach (string name in new[]{dir,Path.Combine(dir,"ImagePacks2"),exe,pvf,
                 Path.Combine(dir,"sk.dat"),Path.Combine(dir,PrecenciaResources.Images),
                 Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"),
                 exe+PrecenciaSix.Before,exe+".bm-before-C101"}) CheckPath(name);
        foreach (string name in new[]{exe+Before,pvf+Before})
        {
            Require(!Directory.Exists(name),"备份位置已被占用。");
            if (File.Exists(name)) CheckPath(name);
        }
        Require(PrecenciaTrial.Hash(Path.Combine(dir,"sk.dat"))==PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(Path.Combine(dir,PrecenciaResources.Images))==PrecenciaResources.TrialImages &&
                PrecenciaTrial.Hash(Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
                "需要保留 C10.1 的配套文件和两份原测试图包。");
    }

    internal BattleThirteen(string folder, Action closed)
    {
        dir=Path.GetFullPath(folder);
        checkClosed=closed;
        exe=Path.Combine(dir,"DNF.exe");
        pvf=Path.Combine(dir,"Script.pvf");
        Verify();
        string seen=PrecenciaTrial.Hash(pvf);
        Restore=seen==C13Data.Hash;
        previous=Restore ? PrecenciaTrial.Hash(pvf+Before) : seen;
        Require(previous==C101 || previous==C11 || previous==C12,
                "请选择已安装 C10.1、C11 或 C12 的独立战法测试副本。");
        from=previous==C101 ? "C10.1" : previous==C11 ? "C11" : "C12";
        resource=previous==C101 ? "from101" : previous==C11 ? "from11" : "from12";
        Current=PrecenciaTrial.Hash(exe);
        // Reproduce exactly this copy's C10 and C10.1 controller. Variants
        // of the B test build have different hashes outside the changed ranges.
        using (var stream=new MemoryStream(0xde15000))
        {
            using (var input=File.OpenRead(exe+PrecenciaSix.Before)) input.CopyTo(stream);
            Require(PrecenciaTrial.Builds.ContainsValue(Hash(stream)), "C6 留存的 C5 程序不匹配。");
            PrecenciaSix.Upgrade(stream);
            PrecenciaSeven.Upgrade(stream);
            ChaserWindows.Apply(stream);
            ChaserRevision.Apply(stream);
            ChaserEightTwo.Upgrade(stream);
            ChaserPress.Apply(stream);
            BattleTen.Upgrade(stream);
            Require(Hash(stream)==PrecenciaTrial.Hash(exe+".bm-before-C101"),"C10 程序备份链不一致。");
            BattleTenOne.Upgrade(stream);
            baseline=Hash(stream);
            C13Data.Upgrade(stream);
            target=Hash(stream);
            if (!Restore) candidate=stream.ToArray();
        }
        Require(Current==(Restore ? target : baseline),"测试程序与备份链不一致。请保留原文件。");
        CheckBackup();
    }

    void CheckBackup()
    {
        if (Restore || File.Exists(exe+Before))
            Require(PrecenciaTrial.Hash(exe+Before)==baseline,"程序备份不匹配，已保留。");
        if (Restore || File.Exists(pvf+Before))
            Require(PrecenciaTrial.Hash(pvf+Before)==previous,"PVF 备份不匹配，已保留。");
    }

    internal void Switch()
    {
        Verify();
        CheckBackup();
        string temp=exe+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool owned=false;
        try
        {
            if (!Restore)
            {
                Require(PrecenciaTrial.Hash(exe)==baseline && PrecenciaTrial.Hash(pvf)==previous,
                        "选择后文件发生变化，请重新核对。");
                using (var staged=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    owned=true;
                    staged.Write(candidate,0,candidate.Length);
                    staged.Flush(true);
                }
                if (!File.Exists(exe+Before)) File.Copy(exe,exe+Before,false);
            }
            var changes=new[] {
                new PrecenciaResources.Change(pvf,pvf+Before,previous,C13Data.Hash,resource,C13Data.Length),
                new PrecenciaResources.Change(exe,exe+Before,baseline,target,null,0)
            };
            PrecenciaResources.Apply(changes,temp,Restore,delegate {
                Verify();
                Require(File.Exists(exe+Before),"程序备份丢失。");
                CheckBackup();
            });
        }
        finally { if (owned) File.Delete(temp); }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var dlg=new OpenFileDialog {
                Title="选择 C10.1、C11 或 C12 独立战法测试副本中的 DNF.exe",
                Filter="测试客户端|DNF.exe",FileName="DNF.exe",RestoreDirectory=true })
            {
                if (dlg.ShowDialog()!=DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(dlg.FileName),"DNF.exe",StringComparison.OrdinalIgnoreCase),
                        "请选择测试副本的 DNF.exe。");
                string path=Path.GetFullPath(dlg.FileName);
                var app=new BattleThirteen(Path.GetDirectoryName(path),delegate { PrecenciaTrial.Closed(path); });
                string task=app.Restore ? "恢复 "+app.from : "从 "+app.from+" 安装 C13";
                string msg=task+"？\r\n"+app.dir+"\r\n\r\n同时切换测试程序和 Script.pvf，保留图包。"
                    +"\r\n仅供独立 PvE 测试。请等测试服同步 "+app.Destination.Substring(0,8)+" 后再登录。";
                if (MessageBox.Show(msg,Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                app.Switch();
                MessageBox.Show(task+"成功。\r\nEXE="+app.ProgramHash.Substring(0,8)
                                +"   PVF="+app.Destination.Substring(0,8),Title);
                return 0;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return 2;
        }
    }
}
