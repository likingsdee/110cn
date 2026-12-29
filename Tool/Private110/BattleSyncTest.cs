// Exercise the actual embedded resource and the original Stage manifest in a fresh lab folder.
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

internal static class BattleSyncTest
{
    static string Hash(string file) {
        using (var sha=SHA256.Create())
        using (var f=File.OpenRead(file)) return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","");
    }
    static void Assert(bool test) { if (!test) throw new InvalidDataException("Switch check failed"); }
    public static void Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]);
        Assert(Path.GetFileName(root)=="BattleMage-Sync");
        string stage=Path.Combine(Path.GetDirectoryName(root),"BattleMage-Stage");
        string fixture=Directory.GetDirectories(stage,"fixture-stage-*")[0];
        string dir=Path.Combine(root,"fixture-"+Guid.NewGuid().ToString("N"));
        Assert(!Directory.Exists(dir));
        Directory.CreateDirectory(dir);
        foreach(string folder in Directory.GetDirectories(fixture,"*",SearchOption.AllDirectories))
            Directory.CreateDirectory(dir+folder.Substring(fixture.Length));
        foreach(string file in Directory.GetFiles(fixture,"*",SearchOption.AllDirectories))
            File.Copy(file,dir+file.Substring(fixture.Length));
        string pvf=Path.Combine(dir,"Script.pvf"),backup=pvf+".bm-before-Sync";
        string exe=Path.Combine(dir,"DNF.exe");
        var flags=BindingFlags.NonPublic|BindingFlags.Instance;
        Action closed=delegate { Assert(Path.GetDirectoryName(dir)==root); };
        var previous=Assembly.LoadFrom(Path.Combine(stage,@"交付\BM-Stage.exe")).GetType("BattleStage",true);
        var install=previous.GetConstructor(flags,null,new[]{typeof(string),typeof(Action)},null);
        var old=install.Invoke(new object[]{dir,closed});
        Assert(!(bool)previous.GetField("Restore",flags).GetValue(old));
        previous.GetMethod("Switch",flags).Invoke(old,null);
        string original=Hash(pvf),expect=Hash(Path.Combine(root,@"final\Script.pvf")),app=Hash(exe);
        Assert(original==Hash(Path.Combine(stage,@"pvf\Script.pvf")));
        var update=Assembly.LoadFrom(Path.Combine(root,@"交付\BM-Sync.exe")).GetType("BattleSync",true);
        var apply=update.GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static);
        apply.Invoke(null,new object[]{dir,false,closed});
        Assert(Hash(pvf)==expect && Hash(backup)==original && Hash(exe)==app);
        Console.WriteLine("installed "+expect+" exe unchanged "+app);
        using (var f=File.Open(backup,FileMode.Open,FileAccess.ReadWrite)) {
            int b=f.ReadByte();f.Position=0;f.WriteByte((byte)(b^1));
        }
        bool rejected=false;
        try { apply.Invoke(null,new object[]{dir,true,closed}); }
        catch(TargetInvocationException ex) { rejected=ex.InnerException is InvalidDataException; }
        Assert(rejected && Hash(pvf)==expect);
        Console.WriteLine("corrupt backup refused");
        using (var f=File.Open(backup,FileMode.Open,FileAccess.ReadWrite)) {
            int b=f.ReadByte();f.Position=0;f.WriteByte((byte)(b^1));
        }
        apply.Invoke(null,new object[]{dir,true,closed});
        Assert(Hash(pvf)==original && !File.Exists(backup) && Hash(exe)==app);
        var back=install.Invoke(new object[]{dir,closed});
        Assert((bool)previous.GetField("Restore",flags).GetValue(back));
        Console.WriteLine("restored "+original+" and verified previous Stage backup chain");
    }
}
