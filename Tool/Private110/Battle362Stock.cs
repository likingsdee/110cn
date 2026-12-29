// Only an installed Final362 test copy, with its original restore points.
// Both candidate EXEs come from the same verified Stage backup.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class Battle362Stock
{
    const string Title="战斗法师 · 煌龙再临回城修正";
    internal static string Switch(string directory,Action closed,Func<bool,bool> confirm)
    {
        string dir=Path.GetFullPath(directory), exe=Path.Combine(dir,"DNF.exe");
        string backup=exe+Battle362.Backup, key;
        using(var sha=SHA256.Create())
            key=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(dir.ToUpperInvariant()))).Replace("-","");
        using(var mutex=new Mutex(false,@"Local\BM-Stage-"+key))
        {
            bool locked;
            try { locked=mutex.WaitOne(0); } catch(AbandonedMutexException) { locked=true; }
            if(!locked) throw new IOException("该测试副本正在切换。");
            string temp=null;
            try
            {
                closed();
                string baseline=Battle362.Verify(dir,true), original, patched;
                string actual=PrecenciaTrial.Hash(exe);
                byte[] old=Battle362.Compose(backup,baseline,out original);
                bool restore=actual!=original;
                byte[] updated=Battle362.Compose(backup,baseline,out patched,"stock");
                if(original==patched || (restore && actual!=patched))
                    throw new InvalidDataException("程序与 FC955186 安装记录不一致，文件已保留。");
                if(!confirm(restore)) return null;
                string target=restore?original:patched;
                byte[] candidate=restore?old:updated;
                string name=exe+"."+Guid.NewGuid().ToString("N")+".candidate";
                using(var output=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    temp=name;
                    output.Write(candidate,0,candidate.Length);
                    output.Flush(true);
                }
                // Treat either direction as an atomic candidate replacement.
                // Never consume or replace the original Final362 backups.
                var change=new PrecenciaResources.Change(exe,backup,actual,target,null,0);
                PrecenciaResources.Apply(new[]{change},temp,false,delegate {
                    if(Battle362.Verify(dir,true)!=baseline)
                        throw new InvalidDataException("还原点发生变化，已停止切换。");
                    closed();
                });
                return target;
            }
            finally
            {
                try { if(temp!=null) File.Delete(temp); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    [STAThread]
    static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            using(var pick=new OpenFileDialog {Title="选择已安装 FC955186 的独立测试副本",
                      Filter="游戏程序|DNF.exe",FileName="DNF.exe",RestoreDirectory=true})
            {
                if(pick.ShowDialog()!=DialogResult.OK) return 1;
                string exe=Path.GetFullPath(pick.FileName);
                if(!Path.GetFileName(exe).Equals("DNF.exe",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择独立测试副本的 DNF.exe。");
                string action="";
                string result=Switch(Path.GetDirectoryName(exe),delegate { PrecenciaTrial.Closed(exe); },
                    delegate(bool restore) {
                        action=restore?"撤销煌龙再临回城修正":"安装煌龙再临回城修正";
                        return MessageBox.Show(action+"？\r\n只切换以下测试程序，PVF 保持 FC955186。\r\n"+exe,
                            Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                    });
                if(result==null) return 1;
                MessageBox.Show(action+"完成。\r\nEXE "+result.Substring(0,8)+"    PVF FC955186",Title);
                return 0;
            }
        }
        catch(Exception ex) { MessageBox.Show(ex.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Error); return 2; }
    }
}
