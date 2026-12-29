// Standalone Final -> Stage PvE upgrade. No launcher, server or network operations.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Change = PrecenciaResources.Change;

internal sealed class BattleStage
{
    const string Title = "战斗法师重做移植 · 演出与护石";
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
    const string Before = ".bm-before-Stage";
    readonly string dir, manifest, inventory;
    readonly Action checkClosed;
    readonly List<Entry> files = new List<Entry>();
    internal readonly bool Restore;
    internal readonly string ProgramHash;
    internal string Destination { get { return Restore ? FinalData.Hash : StageData.Hash; } }

    static void Require(bool test, string msg)
    {
        if (!test) throw new InvalidDataException(msg);
    }

    static void CheckPath(string path, bool optional)
    {
        if (optional)
        {
            Require(!Directory.Exists(path), "备份位置被其他目录占用。");
            if (!File.Exists(path)) return;
        }
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,
                "独立副本、原文件和备份不能是链接。");
    }

    static string Hash(Stream s)
    {
        s.Position=0;
        using (var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
    }

    static string Hash(byte[] content)
    {
        using (var s=new MemoryStream(content,false)) return Hash(s);
    }

    static string Temp(string path)
    {
        return path+"."+Guid.NewGuid().ToString("N")+".tmp";
    }

    // Create and rename only our own temporary files. Never overwrite a prior backup.
    static void Save(string path, byte[] content)
    {
        string temp=Temp(path);
        bool created=false;
        try
        {
            using(var s=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                s.Write(content,0,content.Length);
                s.Flush(true);
            }
            File.Move(temp,path);
            created=false;
        }
        finally { if(created) File.Delete(temp); }
    }

    sealed class Entry
    {
        internal readonly string FileName, Backup, Original, Updated, Current;
        internal readonly Change Work;
        readonly byte[] data;
        internal bool Copied;

        internal Entry(string name, string original, string updated, bool restore,
                       byte[] content, string delta, long length)
        {
            FileName=name;
            Backup=name+Before;
            Original=original;
            Updated=updated;
            Current=PrecenciaTrial.Hash(name);
            // A complete manifest also allows recovery after an interrupted switch.
            Require(Current==original || (restore && Current==updated),
                    Path.GetFileName(name)+" 和此副本的版本或备份不一致。");
            if (Current!=(restore ? original : updated))
            {
                data=restore ? null : content;
                Work=new Change(name,Backup,original,updated,delta,length);
            }
            CheckBackup(restore);
        }

        internal void CheckBackup(bool complete)
        {
            CheckPath(Backup,true);
            if (File.Exists(Backup) || (complete && Work!=null))
                Require(PrecenciaTrial.Hash(Backup)==Original,
                        Path.GetFileName(Backup)+" 已变化，请保留原文件。");
        }

        internal void Prepare(bool restore)
        {
            if (Work==null) return;
            if (data==null) Work.Prepare(restore,null);
            else
            {
                string candidate=Temp(FileName);
                Save(candidate,data);
                try { Work.Prepare(false,candidate); }
                finally { File.Delete(candidate); }
            }
            if (restore || File.Exists(Backup)) return;
            string temp=Temp(Backup);
            bool created=false;
            try
            {
                using (var source=File.OpenRead(FileName))
                using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    source.CopyTo(output);
                    output.Flush(true);
                }
                Require(PrecenciaTrial.Hash(temp)==Original, "备份内容校验失败。");
                File.Move(temp,Backup);
                created=false;
                Copied=true;
            }
            finally { if(created) File.Delete(temp); }
        }
    }

    void Verify()
    {
        checkClosed();
        foreach (string name in new[]{dir,Path.Combine(dir,"ImagePacks2"), Path.Combine(dir,"SoundPacks")})
            CheckPath(name,false);
        foreach (string name in new[]{"DNF.exe","Script.pvf","sk.dat",PrecenciaResources.Images,
                 @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK",
                 "DNF.exe"+PrecenciaSix.Before,"DNF.exe.bm-before-C101","audio.xml",
                 @"SoundPacks\sounds_char_wizard.npk",@"SoundPacks\sounds_char_wizard_effect.npk"})
            CheckPath(Path.Combine(dir,name),false);
        CheckPath(manifest,true);
        Require(PrecenciaTrial.Hash(Path.Combine(dir,"sk.dat"))==PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
                "请保留原有的配套文件和煌龙天临图包。");
    }

    void Sound(string relative, Func<byte[],byte[]> patch)
    {
        string path=Path.Combine(dir,relative);
        CheckPath(path+Before,true);
        string from=Restore && File.Exists(path+Before) ? path+Before : path;
        byte[] raw=File.ReadAllBytes(from);
        string prior=Hash(raw);
        byte[] output=patch(raw);
        files.Add(new Entry(path,prior,Hash(output),Restore,output,null,0));
    }

    internal BattleStage(string folder, Action closed)
    {
        dir=Path.GetFullPath(folder);
        checkClosed=closed;
        string exe=Path.Combine(dir,"DNF.exe");
        manifest=exe+Before+".sha256";
        Verify();
        Restore=File.Exists(manifest);
        files.Add(new Entry(Path.Combine(dir,"Script.pvf"),FinalData.Hash,StageData.Hash,
                            Restore,null,"pvf",StageData.Length));
        files.Add(new Entry(Path.Combine(dir,PrecenciaResources.Images),FinalData.Images,StageData.Images,
                            Restore,null,"art",StageData.Size));

        // Rebuild this exact variant from its own backup chain. Do not
        // assume that the player's executable matches a single lab hash.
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
            C14Data.Upgrade(stream);
            FinalData.Upgrade(stream);
            string baseline=Hash(stream);
            StageData.Upgrade(stream);
            string target=Hash(stream);
            ProgramHash=Restore ? baseline : target;
            Sound("audio.xml",VoiceStage.Patch);
            Sound(@"SoundPacks\sounds_char_wizard.npk",delegate(byte[] b){return VoiceStage.Pack(b,false);});
            Sound(@"SoundPacks\sounds_char_wizard_effect.npk",delegate(byte[] b){return VoiceStage.Pack(b,true);});
            // Replace the program last, once the accompanying data has passed verification.
            files.Add(new Entry(exe,baseline,target,Restore,Restore ? null : stream.ToArray(),null,0));
        }
        var list=new StringBuilder("BM-Stage 1\r\n");
        foreach (var part in files)
            list.Append(part.Original+" "+part.Updated+" "+Path.GetFileName(part.FileName)+"\r\n");
        inventory=list.ToString();
        CheckManifest(Restore);
    }

    void CheckManifest(bool needed)
    {
        CheckPath(manifest,true);
        Require(File.Exists(manifest)==needed && (!needed || File.ReadAllText(manifest)==inventory),
                "还原清单与此副本不匹配。请保留清单和全部备份，勿混用其他副本。");
    }

    void Compare(bool finished)
    {
        foreach (var part in files)
        {
            string expected=finished ? (Restore ? part.Original : part.Updated) : part.Current;
            Require(PrecenciaTrial.Hash(part.FileName)==expected,
                    Path.GetFileName(part.FileName)+" 在切换期间发生变化。");
            part.CheckBackup(true);
        }
    }

    void Apply()
    {
        bool committed=false, created=false;
        Verify();
        CheckManifest(Restore);
        try
        {
            foreach (var part in files) part.Prepare(Restore);
            Compare(false);
            if (!Restore)
            {
                Save(manifest,Encoding.UTF8.GetBytes(inventory));
                created=true;
            }
            CheckManifest(true);
            Verify();
            foreach (var part in files)
                if (part.Work!=null) part.Work.Install(Restore);
            Compare(true);
            committed=true;
        }
        catch
        {
            Exception failure=null;
            for (int i=files.Count-1;i>=0;--i)
                try { if (files[i].Work!=null) files[i].Work.Rollback(); }
                catch (Exception e) { failure=e; }
            if (failure!=null)
                throw new IOException("撤销未完成，请勿启动。保留全部备份和清单，再用同一工具还原。"+failure.Message, failure);
            // Only discard backups created by this failed attempt after proving
            // the selected files have all been returned to the pre-switch state.
            if (!Restore)
            {
                foreach (var part in files)
                    Require(PrecenciaTrial.Hash(part.FileName)==part.Current,
                            "检测到外部改动，请保留清单和备份，暂勿启动。");
                if (created) File.Delete(manifest);
                foreach (var part in files)
                    if (part.Copied && PrecenciaTrial.Hash(part.Backup)==part.Original)
                        File.Delete(part.Backup);
            }
            throw;
        }
        finally
        {
            foreach (var part in files)
                if (part.Work!=null) part.Work.Cleanup(committed,Restore);
        }
        if (Restore)
        {
            foreach (var part in files)
                if (part.Work==null && part.Original!=part.Updated && File.Exists(part.Backup)
                    && PrecenciaTrial.Hash(part.Backup)==part.Original) File.Delete(part.Backup);
            File.Delete(manifest);
        }
    }

    internal void Switch()
    {
        using (var guard=new Mutex(false,@"Local\BM-Stage-"+Hash(Encoding.UTF8.GetBytes(dir.ToUpperInvariant()))))
        {
            bool acquired;
            try { acquired=guard.WaitOne(0); }
            catch (AbandonedMutexException) { acquired=true; }
            Require(acquired,"此目录正在切换，请稍后重试。");
            try { Apply(); }
            finally { guard.ReleaseMutex(); }
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using (var dlg=new OpenFileDialog {
                Title="选择已装战法最终版的独立副本中的 DNF.exe",
                Filter="测试客户端|DNF.exe",FileName="DNF.exe",RestoreDirectory=true })
            {
                if (dlg.ShowDialog()!=DialogResult.OK) return 1;
                Require(String.Equals(Path.GetFileName(dlg.FileName),"DNF.exe",StringComparison.OrdinalIgnoreCase),
                        "请选择独立副本的 DNF.exe。");
                string path=Path.GetFullPath(dlg.FileName);
                var app=new BattleStage(Path.GetDirectoryName(path),delegate { PrecenciaTrial.Closed(path); });
                string task=app.Restore ? "还原到最终版 7326ED30" : "安装演出与护石更新";
                string msg=task+"？\r\n"+app.dir+"\r\n\r\n核对程序、Script.pvf、化身图包、声音清单和两个声音包。"
                    +"\r\n相同的声音文件保留原样。仅限独立 PvE 副本。"
                    +"\r\n请等测试服同步 "+app.Destination.Substring(0,8)+" 后再登录。";
                if (MessageBox.Show(msg,Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                app.Switch();
                MessageBox.Show(task+"成功。\r\nEXE="+app.ProgramHash.Substring(0,8)
                                +"   PVF="+app.Destination.Substring(0,8)
                                +"   NPK="+(app.Restore ? FinalData.Images : StageData.Images).Substring(0,8),Title);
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
