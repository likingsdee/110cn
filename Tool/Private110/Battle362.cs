// Standalone Timing -> 362 switch. No launch, downloads or registry writes.
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

internal static class Battle362
{
    const string Stage="F27E9273719ACE335B0D90658E0C599E01AC38A5198A5AABC3521F2CDED4E310";
    const string Advent="30B8E36641448CA17A6B71193BDA0C37432C2CDD67EEAB420F8377039B77FA40";
#if BM_FINAL362
    internal const string Backup=".bm-before-Final362";
    const string Caption="战斗法师 · 34.3.6.2 最终版独立测试";
    const int Growth=0xd000;
    const string Scope="切换此目录的 DNF.exe、Script.pvf 和配套女法师音效包";
#else
    const string Backup=".bm-before-362";
    const string Caption="战斗法师 · 34.3.6.2 独立测试";
    const int Growth=0x1000;
    const string Scope="仅切换此目录的 DNF.exe 与 Script.pvf";
#endif
    static void Require(bool valid,string detail)
    {
        if (!valid) throw new InvalidDataException(detail);
    }
    static void Local(string file)
    {
        Require((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"请选择独立目录，不能是链接。");
    }
    static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-",""); }
    internal static string Verify(string dir,bool restore)
    {
        Local(dir);
        Local(Path.Combine(dir,"ImagePacks2"));
        string exe=Path.Combine(dir,"DNF.exe"),pvf=Path.Combine(dir,"Script.pvf");
        string manifest=exe+".bm-before-Stage.sha256";
        Require(File.Exists(manifest),"缺少 Stage 清单。请选择已安装 0D0DF6E9 的独立副本。");
        Local(manifest);
        string[] inventory=File.ReadAllLines(manifest);
        string hash=PrecenciaTrial.Hash(restore?exe+Backup:exe);
        Require(inventory.Length==7 && inventory[0]=="BM-Stage 1" &&
            inventory[6].EndsWith(" "+hash+" DNF.exe",StringComparison.Ordinal) &&
            inventory[1].EndsWith(" "+Stage+" Script.pvf",StringComparison.Ordinal),"Stage 清单与程序不符。");
        Require(PrecenciaTrial.Hash(Path.Combine(dir,"sk.dat"))==PrecenciaTrial.Side &&
            PrecenciaTrial.Hash(Path.Combine(dir,PrecenciaResources.Images))==SyncData.Art &&
            PrecenciaTrial.Hash(Path.Combine(dir,@"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"))==Advent,
            "配套文件或图包不符。");
        Require(PrecenciaTrial.Hash(pvf)==(restore?SyncData.After:SyncData.Before),"当前 Script.pvf 版本不匹配。");
        if (restore || File.Exists(exe+Backup))
            Require(PrecenciaTrial.Hash(exe+Backup)==hash,"程序还原点不符。");
        if (restore || File.Exists(pvf+Backup))
            Require(PrecenciaTrial.Hash(pvf+Backup)==SyncData.Before,"PVF 还原点不符。");
#if BM_FINAL362
        Battle362Sound.Prepare(dir,restore);
#endif
        return hash;
    }

    internal static byte[] Compose(string input,string baseline,out string trial,string recipe="edits")
    {
        using(var reader=new BinaryReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(recipe)))
        using(var sha=SHA256.Create())
        {
            int before=reader.ReadInt32(), extra=reader.ReadInt32(), count=reader.ReadInt32();
            Require(before==0xDE18000 && extra==Growth && count>0 && count<=100,"差分头错误。");
            byte[] image=File.ReadAllBytes(input);
            Require(image.Length==before && Hex(sha.ComputeHash(image))==baseline,"程序基线已变化。");
            Array.Resize(ref image,before+extra);
            int end=0;
            for(int i=0;i<count;++i)
            {
                int p=reader.ReadInt32(),len=reader.ReadInt32();
                Require(p>=end && len>0 && len<=image.Length-p,"差分范围错误。");
                end=p+len;
                for(int j=p;j<end;++j)
                    Require(image[j]==reader.ReadByte(),"此程序的技能代码不匹配，已停止。");
                for(int j=p;j<end;++j) image[j]=reader.ReadByte();
            }
            Require(reader.BaseStream.ReadByte()==-1,"差分长度错误。");
            trial=Hex(sha.ComputeHash(image));
            return image;
        }
    }
    internal static void Apply(string dir,bool restore,Action closed)
    {
        dir=Path.GetFullPath(dir);
        string exe=Path.Combine(dir,"DNF.exe"),pvf=Path.Combine(dir,"Script.pvf"),key;
        using(var sha=SHA256.Create()) key=Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(dir.ToUpperInvariant())));
        using(var mutex=new Mutex(false,@"Local\BM-Stage-"+key))
        {
            bool locked;
            try { locked=mutex.WaitOne(0); } catch(AbandonedMutexException) { locked=true; }
            Require(locked,"该副本正在切换。");
            string tmp=null;
            try
            {
                closed();
                string before=Verify(dir,restore),after;
                byte[] image=Compose(restore?exe+Backup:exe,before,out after);
                string current=restore?after:before;
                Require(PrecenciaTrial.Hash(exe)==current,"当前程序不匹配，已保留文件。");
                if (!restore)
                {
                    string name=exe+"."+Guid.NewGuid().ToString("N")+".candidate";
                    using(var file=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        tmp=name;
                        file.Write(image,0,image.Length);
                        file.Flush(true);
                    }
                    if (!File.Exists(exe+Backup)) File.Copy(exe,exe+Backup,false);
                }
                var parts=new System.Collections.Generic.List<PrecenciaResources.Change>();
                parts.Add(new PrecenciaResources.Change(pvf,pvf+Backup,SyncData.Before,SyncData.After,"pvf",SyncData.Length));
#if BM_FINAL362
                var sound=Battle362Sound.Prepare(dir,restore);
                if(sound!=null) parts.Add(sound);
#endif
                parts.Add(new PrecenciaResources.Change(exe,exe+Backup,before,after,null,0));
                PrecenciaResources.Apply(parts.ToArray(),tmp,restore,delegate {
                    closed();
                    Require(Verify(dir,restore)==before && PrecenciaTrial.Hash(exe+Backup)==before &&
                            PrecenciaTrial.Hash(exe)==current,"切换前检测到文件变更。");
                });
            }
            finally
            {
                mutex.ReleaseMutex();
                if(tmp!=null) File.Delete(tmp);
            }
        }
    }
    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using(var dialog=new OpenFileDialog {Title="选择 0D0DF6E9 独立测试副本",Filter="游戏程序|DNF.exe",
                                                 FileName="DNF.exe",RestoreDirectory=true})
            {
                if(dialog.ShowDialog()!=DialogResult.OK) return 1;
                string exe=Path.GetFullPath(dialog.FileName);
                Require(Path.GetFileName(exe).Equals("DNF.exe",StringComparison.OrdinalIgnoreCase),"请选择 DNF.exe。");
                string dir=Path.GetDirectoryName(exe),pvf=Path.Combine(dir,"Script.pvf");
                bool restore=PrecenciaTrial.Hash(pvf)==SyncData.After;
                string goal=(restore?SyncData.Before:SyncData.After).Substring(0,8);
                string warning=restore?"还原到 0D0DF6E9":"安装测试包 "+goal+
                    "\r\n请先在旧版核对所有加点页，退强化炫纹，再退炫纹付费等级。换版后按 0 SP 退点，无法返还旧消耗。";
                if(MessageBox.Show(warning+"\r\n\r\n"+Scope+"\r\n"+dir+
                    "\r\n\r\n确认是独立测试副本并继续？",Caption,MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1;
                Apply(dir,restore,delegate { PrecenciaTrial.Closed(exe); });
                MessageBox.Show("已校验 PVF "+goal+"，EXE "+PrecenciaTrial.Hash(exe).Substring(0,8)+
                    "。请等测试服同步后再登录。",Caption);
            }
            return 0;
        }
        catch(Exception ex) { MessageBox.Show(ex.Message,Caption,MessageBoxButtons.OK,MessageBoxIcon.Error); return 2; }
    }
}
