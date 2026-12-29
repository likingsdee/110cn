// Exercise both independent installers only in a fresh local fixture.
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

internal static class BattleTimingTest
{
#if BM_REVIEW
    const string Prior="Timing", Next="Review";
    const string StageHash="3A7956C9B78095CBABBB14FA10C6EED3B8901798D431FF1D39F14BF7539414C9";
#else
    const string Prior="Sync", Next="Timing";
    const string StageHash="F27E9273719ACE335B0D90658E0C599E01AC38A5198A5AABC3521F2CDED4E310";
#endif
    static string Hash(string path)
    {
        using(var sha=SHA256.Create())
        using(var file=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
    }

    static void Check(bool ok,string what)
    {
        if(!ok) throw new InvalidDataException(what);
    }

    static void Apply(MethodInfo apply,string dir,bool restore,bool refuse)
    {
        int n=0;
        Action closed=delegate { n++; };
        try { apply.Invoke(null,new object[]{dir,restore,closed}); }
        catch(TargetInvocationException ex)
        {
            if(refuse && ex.InnerException is InvalidDataException) return;
            throw;
        }
        Check(!refuse && n==2,"Unexpected switching result");
    }

    static MethodInfo Installer(string path)
    {
        return Assembly.LoadFrom(path).GetType("BattleSync",true)
            .GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static);
    }

    public static void Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]);
        Check(Path.GetFileName(root)=="BattleMage-"+Next,"Lab only");
        string sync=Path.Combine(Path.GetDirectoryName(root),"BattleMage-"+Prior);
        string dir=Path.Combine(root,"fixture-"+Guid.NewGuid().ToString("N"));
        Check(!Directory.Exists(dir),"Fresh fixture required");
        string from=null;
        foreach(string sample in Directory.GetDirectories(sync,"fixture-*"))
        {
            if(File.Exists(Path.Combine(sample,"DNF.exe.bm-before-Stage.sha256")) &&
               !File.Exists(Path.Combine(sample,"Script.pvf.bm-before-"+Prior)) &&
               Hash(Path.Combine(sample,"Script.pvf"))==StageHash)
            { from=sample;break; }
        }
        Check(from!=null,"Missing restored Stage test fixture");
        Directory.CreateDirectory(Path.Combine(dir,"ImagePacks2"));
        string[] stable={"DNF.exe","sk.dat","DNF.exe.bm-before-Stage.sha256",
            @"ImagePacks2\sprite_character_mage_effect_exticion.NPK",
            @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"};
        foreach(string p in stable) File.Copy(Path.Combine(from,p),Path.Combine(dir,p));
        string pvf=Path.Combine(dir,"Script.pvf");
        string saved=pvf+".bm-before-"+Next,older=pvf+".bm-before-"+Prior;
        File.Copy(Path.Combine(from,"Script.pvf"),pvf);
        var update=Installer(Path.Combine(root,@"交付\BM-"+Next+".exe"));
        var baseline=Installer(Path.Combine(sync,@"交付\BM-"+Prior+".exe"));
        Apply(update,dir,false,true);
        Check(Hash(pvf)==StageHash && !File.Exists(saved),"Wrong baseline accepted");
        Console.WriteLine("Refused "+StageHash.Substring(0,8));
        Apply(baseline,dir,false,false);
        Check(Hash(pvf)==SyncData.Before && Hash(older)==StageHash,"Baseline chain");
        Apply(update,dir,false,false);
        Check(Hash(pvf)==SyncData.After && Hash(saved)==SyncData.Before,"Install hash");
        Console.WriteLine("Installed "+SyncData.After);
        using(var stream=File.Open(saved,FileMode.Open,FileAccess.ReadWrite))
        {
            int value=stream.ReadByte();
            stream.Position=0;
            stream.WriteByte((byte)(value^1));
        }
        Apply(update,dir,true,true);
        Check(Hash(pvf)==SyncData.After,"Broken backup altered installation");
        Console.WriteLine("Refused damaged backup");
        using(var stream=File.Open(saved,FileMode.Open,FileAccess.ReadWrite))
        {
            int value=stream.ReadByte();
            stream.Position=0;
            stream.WriteByte((byte)(value^1));
        }
        Apply(update,dir,true,false);
        Check(Hash(pvf)==SyncData.Before && !File.Exists(saved),"Rollback hash");
        Check(Hash(older)==StageHash,"Prior backup changed");
        foreach(string p in stable)
            Check(Hash(Path.Combine(dir,p))==Hash(Path.Combine(from,p)),"Changed "+p);
        Console.WriteLine("Restored "+SyncData.Before+"; preserved prior backup, EXE, both NPKs, sk.dat and manifest");
    }
}
