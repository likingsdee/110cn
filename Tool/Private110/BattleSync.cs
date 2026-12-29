// Independent single-step builds. Only Script.pvf is replaced.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class BattleSync
{
    const string Advent = "30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
#if BM_REVIEW
    const string Caption = "战斗法师 · 觉醒与炫纹测试";
    const string Backup = ".bm-before-Review";
    const string Stage = "F27E9273719ACE335B0D90658E0C599E01AC38A5198A5AABC3521F2CDED4E310";
    const string Input = "三技能演出时序 0D0DF6E9";
#elif BM_TIMING
    const string Caption = "战斗法师 · 三技能演出时序";
    const string Backup = ".bm-before-Timing";
    const string Stage = "F27E9273719ACE335B0D90658E0C599E01AC38A5198A5AABC3521F2CDED4E310";
    const string Input = "演出校准 3A7956C9";
#else
    const string Caption = "战斗法师 · 演出校准";
    const string Backup = ".bm-before-Sync";
    const string Stage = SyncData.Before;
    const string Input = "演出与护石更新";
#endif

    static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    static void LocalPath(string path)
    {
        Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0, "请使用独立测试副本，不能选择链接。");
    }

    static string Verify(string dir, bool restore)
    {
        LocalPath(dir);
        LocalPath(Path.Combine(dir,"ImagePacks2"));
        string exe=Path.Combine(dir,"DNF.exe");
        string record=exe+".bm-before-Stage.sha256";
        LocalPath(record);
        string[] inventory=File.ReadAllLines(record);
        string hash=PrecenciaTrial.Hash(exe);
        Require(inventory.Length==7 && inventory[0]=="BM-Stage 1" &&
                inventory[6].EndsWith(" "+hash+" DNF.exe",StringComparison.Ordinal) &&
                inventory[1].EndsWith(" "+Stage+" Script.pvf",StringComparison.Ordinal),
                "请使用已安装"+Input+"的独立副本，保留原来的还原清单。");
        Require(PrecenciaTrial.Hash(Path.Combine(dir,"sk.dat"))==PrecenciaTrial.Side &&
                PrecenciaTrial.Hash(Path.Combine(dir,PrecenciaResources.Images))==SyncData.Art &&
                PrecenciaTrial.Hash(Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
                "化身图包、煌龙天临图包或客户端配套文件不符。");
        string path=Path.Combine(dir,"Script.pvf");
        Require(PrecenciaTrial.Hash(path)==(restore?SyncData.After:SyncData.Before),"当前 PVF 与本次操作不符。");
        if (File.Exists(path+Backup) || restore)
            Require(PrecenciaTrial.Hash(path+Backup)==SyncData.Before,"备份不匹配，已保留原文件。");
        return hash;
    }

    internal static void Apply(string dir, bool restore, Action closed)
    {
        dir=Path.GetFullPath(dir);
        string path=Path.Combine(dir,"Script.pvf"), key;
        using(var sha=SHA256.Create())
            key=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(dir.ToUpperInvariant()))).Replace("-","");
        using(var guard=new Mutex(false,@"Local\BM-Stage-"+key))
        {
            bool locked;
            try { locked=guard.WaitOne(0); }
            catch (AbandonedMutexException) { locked=true; }
            Require(locked,"此副本正在切换。");
            try
            {
                closed();
                string hash=Verify(dir,restore);
                var change=new PrecenciaResources.Change(path,path+Backup,SyncData.Before,SyncData.After,"pvf",SyncData.Length);
                bool done=false;
                try
                {
                    change.Prepare(restore,null);
                    closed();
                    Require(Verify(dir,restore)==hash,"程序刚被修改，已停止。");
                    change.Install(restore);
                    Require(PrecenciaTrial.Hash(path+Backup)==SyncData.Before,"还原点异常。");
                    done=true;
                }
                catch { change.Rollback(); throw; }
                finally { change.Cleanup(done,restore); }
            }
            finally { guard.ReleaseMutex(); }
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using(var dialog=new OpenFileDialog {
                Title="选择已装"+Input+"的独立测试副本", Filter="测试程序|DNF.exe",
                FileName="DNF.exe", RestoreDirectory=true })
            {
                if (dialog.ShowDialog()!=DialogResult.OK) return 1;
                string exe=Path.GetFullPath(dialog.FileName);
                Require(String.Equals(Path.GetFileName(exe),"DNF.exe",StringComparison.OrdinalIgnoreCase),"请选择 DNF.exe。");
                string dir=Path.GetDirectoryName(exe);
                bool restore=PrecenciaTrial.Hash(Path.Combine(dir,"Script.pvf"))==SyncData.After;
                string goal=(restore?SyncData.Before:SyncData.After).Substring(0,8);
                string question=(restore?"恢复上版":"安装"+Caption)+"，切换到 "+goal+"？\r\n"+dir+
                    "\r\n\r\n只切换 Script.pvf。请在测试服同步后登录。";
#if BM_REVIEW
                if (!restore) question+="\r\n\r\n旧角色请先在旧版本退掉各加点页中付费的炫纹等级。新表退点无法返还旧 SP。未处理请选择“否”。";
#endif
                if (MessageBox.Show(question,Caption,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                Apply(dir,restore,delegate { PrecenciaTrial.Closed(exe); });
                MessageBox.Show("已切换并校验 Script.pvf "+goal+"。",Caption);
            }
            return 0;
        }
        catch(Exception e) { MessageBox.Show(e.Message,Caption,MessageBoxButtons.OK,MessageBoxIcon.Error); return 2; }
    }
}
