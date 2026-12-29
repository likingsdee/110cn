// Standalone switch for known, previously installed Battle Mage test copies.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class BattleFinal
{
    const string Title = "战斗法师重做移植 · 最终版";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    const string Before = ".bm-before-Final";
    readonly string dir, exe, pvf, images, baseline, target;
    readonly string from, sourceScript, sourceArt;
    readonly byte[] candidate;
    readonly Action checkClosed;
    internal readonly bool Restore;
    internal readonly string Current;
    internal string Destination { get { return Restore ? sourceScript : FinalData.Hash; } }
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
        foreach (string name in new[]{exe+Before,pvf+Before,images+Before})
        {
            Require(!Directory.Exists(name),"备份位置已被占用。");
            if (File.Exists(name)) CheckPath(name);
        }
        Require(PrecenciaTrial.Hash(Path.Combine(dir,"sk.dat"))==PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
                "需要保留原有的配套文件和煌龙天临图包。");
    }

    internal BattleFinal(string folder, Action closed)
    {
        dir=Path.GetFullPath(folder);
        checkClosed=closed;
        exe=Path.Combine(dir,"DNF.exe");
        pvf=Path.Combine(dir,"Script.pvf");
        images=Path.Combine(dir,PrecenciaResources.Images);
        Verify();
        string seen=PrecenciaTrial.Hash(pvf);
        Restore=seen==FinalData.Hash;
        sourceScript=Restore ? PrecenciaTrial.Hash(pvf+Before) : seen;
        Require(sourceScript==C13Data.Hash || sourceScript==C14Data.Hash,
                "请选择 C13 或 C14 独立副本，保留之前安装时生成的程序备份。");
        from=sourceScript==C13Data.Hash ? "13" : "14";
        sourceArt=from=="13" ? PrecenciaResources.TrialImages : C14Data.Images;
        Require(PrecenciaTrial.Hash(images)==(Restore ? FinalData.Images : sourceArt),
                "化身图包和 PVF 不配套。请核对所选目录。");
        Current=PrecenciaTrial.Hash(exe);
        // Reproduce exactly this copy's C10 and C10.1 controller. Variants
        // of the B test build have different hashes outside the changed ranges.
        using (var stream=new MemoryStream(0xde18000))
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
            C13Data.Upgrade(stream);
            string c13=Hash(stream);
            C14Data.Upgrade(stream);
            baseline=from=="13" ? c13 : Hash(stream);
            FinalData.Upgrade(stream);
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
            Require(PrecenciaTrial.Hash(pvf+Before)==sourceScript,"PVF 备份不匹配，已保留。");
        if (Restore || File.Exists(images+Before))
            Require(PrecenciaTrial.Hash(images+Before)==sourceArt,"图包备份不匹配，已保留。");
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
                Require(PrecenciaTrial.Hash(exe)==baseline && PrecenciaTrial.Hash(pvf)==sourceScript,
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
                new PrecenciaResources.Change(pvf,pvf+Before,sourceScript,FinalData.Hash,"pvf"+from,FinalData.Length),
                new PrecenciaResources.Change(images,images+Before,sourceArt,FinalData.Images,"art"+from,FinalData.Size),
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
                Title="选择已装 C13 或 C14 的独立副本中的 DNF.exe",
                Filter="测试客户端|DNF.exe",FileName="DNF.exe",RestoreDirectory=true })
            {
                if (dlg.ShowDialog()!=DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(dlg.FileName),"DNF.exe",StringComparison.OrdinalIgnoreCase),
                        "请选择测试副本的 DNF.exe。");
                string path=Path.GetFullPath(dlg.FileName);
                var app=new BattleFinal(Path.GetDirectoryName(path),delegate { PrecenciaTrial.Closed(path); });
                string task=app.Restore ? "还原到 C"+app.from : "从 C"+app.from+" 升级到最终版";
                string msg=task+"？\r\n"+app.dir+"\r\n\r\n同时切换测试程序、Script.pvf 和化身图包。"
                    +"\r\n仅限独立 PvE 副本。请等测试服同步 "+app.Destination.Substring(0,8)+" 后再登录。";
                if (MessageBox.Show(msg,Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                app.Switch();
                MessageBox.Show(task+"成功。\r\nEXE="+app.ProgramHash.Substring(0,8)
                                +"   PVF="+app.Destination.Substring(0,8)
                                +"   NPK="+(app.Restore ? app.sourceArt : FinalData.Images).Substring(0,8),Title);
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
