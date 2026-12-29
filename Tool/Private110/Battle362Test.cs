using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

internal static class Battle362Test
{
#if BM_FINAL362
    const string Root="BattleMage-Final362", Suffix=".bm-before-Final362";
#else
    const string Root="BattleMage-Release362", Suffix=".bm-before-362";
#endif
    static void Check(bool ok,string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }
    static string Hash(string path)
    {
        using(var sha=SHA256.Create())
        using(var file=File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
    }
    static void Flip(string path)
    {
        using(var f=File.Open(path,FileMode.Open,FileAccess.ReadWrite))
        {
            f.Position=0x16618f8;
            int v=f.ReadByte();
            f.Position--;
            f.WriteByte((byte)(v^1));
        }
    }
    public static void Main(string[] args)
    {
        string root=Path.GetFullPath(args[0]),source=Path.GetFullPath(args[1]);
        Check(Path.GetFileName(root)==Root &&
              Path.GetFileName(source).StartsWith("fixture-") &&
              Hash(Path.Combine(source,"Script.pvf"))==SyncData.Before,"Lab baseline only");
        string dir=Path.Combine(root,"fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir,"ImagePacks2"));
        string[] files={"DNF.exe","Script.pvf","sk.dat","DNF.exe.bm-before-Stage.sha256",
            @"ImagePacks2\sprite_character_mage_effect_exticion.NPK",
            @"ImagePacks2\sprite_character_mage_effect_dragonspearadvent.NPK"};
        foreach(string file in files) File.Copy(Path.Combine(source,file),Path.Combine(dir,file));
        string exe=Path.Combine(dir,files[0]),pvf=Path.Combine(dir,files[1]);
        string old=Hash(exe),backup=exe+Suffix,backpvf=pvf+Suffix;
        int fileCount=4;
#if BM_FINAL362
        string audio=Path.GetFullPath(args[2]);
        Check(Path.GetFileName(audio).StartsWith("fixture-"),"Lab audio only");
        Directory.CreateDirectory(Path.Combine(dir,"SoundPacks"));
        string[] sounds={"audio.xml",@"SoundPacks\sounds_char_wizard.npk",@"SoundPacks\sounds_char_wizard_effect.npk"};
        foreach(string file in sounds) File.Copy(Path.Combine(audio,file),Path.Combine(dir,file));
        string effect=Path.Combine(dir,sounds[2]),stock=Hash(effect);
        fileCount++;
#endif
        var apply=Assembly.LoadFrom(Path.Combine(root,"BM-362.exe")).GetType("Battle362",true)
                .GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static);
        Action<bool,int> run=delegate(bool restore,int expect) {
            int count=0;
            Action closed=delegate { ++count; };
            try { apply.Invoke(null,new object[]{dir,restore,closed}); }
            catch(TargetInvocationException e)
            {
                if (expect==1 && e.InnerException is InvalidDataException) return;
                if (expect==2 && e.InnerException is IOException && count==2) return;
                throw;
            }
            Check(expect==0 && count==2,"unexpected switch");
        };
        Flip(exe);
        run(false,1);
        Flip(exe);
        Check(Hash(exe)==old && !File.Exists(backup) && !File.Exists(backpvf),"baseline rejection");
        Console.WriteLine("PASS wrong executable refused");
        using(var locked=File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read)) run(false,2);
        Check(Hash(exe)==old && Hash(pvf)==SyncData.Before && !File.Exists(backpvf),"partial commit rollback");
#if BM_FINAL362
        Check(Hash(effect)==stock && !File.Exists(effect+Suffix),"audio rollback");
        Console.WriteLine("PASS failed EXE replacement reverted both PVF and audio");
#else
        Console.WriteLine("PASS failed second replacement reverted first");
#endif
        run(false,0);
        string after=Hash(exe);
        Check(Hash(pvf)==SyncData.After && Hash(backup)==old && Hash(backpvf)==SyncData.Before,"install");
        if(old.StartsWith("2F66EF2F")) Check(after==SyncData.Exe,"Lab hash");
        Console.WriteLine("PASS install "+after+" "+Hash(pvf));
#if BM_FINAL362
        Check(Hash(effect)=="C66E12747D05C61AAA0199283C9597648459628CB2167E610D3CD57FDC4668C6" &&
              Hash(effect+Suffix)==stock,"audio install");
        Console.WriteLine("PASS effect switch "+Hash(effect));
        if(args.Length==4)
        {
            var fix=Assembly.LoadFrom(Path.GetFullPath(args[3])).GetType("Battle362Stock",true)
                .GetMethod("Switch",BindingFlags.NonPublic|BindingFlags.Static);
            Func<bool,bool,string> toggle=delegate(bool undo,bool allow) {
                Action closed=delegate {};
                Func<bool,bool> confirm=delegate(bool restore) {
                    Check(undo==restore,"incorrect stock update direction");
                    return allow;
                };
                return (string)fix.Invoke(null,new object[]{dir,closed,confirm});
            };
            Check(toggle(false,false)==null && Hash(exe)==after,"cancel");
            Flip(exe);
            bool refused=false;
            try { toggle(false,true); }
            catch(TargetInvocationException ex) { refused=ex.InnerException is InvalidDataException; }
            Flip(exe);
            Check(refused && Hash(exe)==after,"foreign program");
            string edited=toggle(false,true);
            Check(edited==Hash(exe) && edited!=after && Hash(pvf)==SyncData.After &&
                Hash(backup)==old && Hash(backpvf)==SyncData.Before,"112 update");
            if(after==SyncData.Exe)
                Check(edited=="D3AD9C5CF8B844F24360ED17F12165FB81D15C7EEEA14F7A05321F2918D4A7C5","112 recipe");
            run(true,1);
            Check(toggle(true,true)==after && Hash(exe)==after,"112 undo");
            Console.WriteLine("PASS 112 cancel, mismatch, EXE-only update, restore order and undo "+edited);
        }
#endif
        run(false,1);
        Flip(backup);
        run(true,1);
        Flip(backup);
        Check(Hash(exe)==after && Hash(pvf)==SyncData.After,"bad backup changed client");
        run(true,0);
        run(true,1);
        foreach(string file in files) Check(Hash(Path.Combine(source,file))==Hash(Path.Combine(dir,file)),file);
        Check(!File.Exists(backup) && !File.Exists(backpvf) &&
              Directory.GetFiles(dir).Length==fileCount,"leftovers");
#if BM_FINAL362
        foreach(string file in sounds) Check(Hash(Path.Combine(audio,file))==Hash(Path.Combine(dir,file)),file);
        Check(Directory.GetFiles(Path.Combine(dir,"SoundPacks")).Length==2,"audio leftovers");
        Console.WriteLine("PASS audio restore, nine baseline hashes verified");
#endif
        Console.WriteLine("PASS duplicate, damaged backup, restore, second restore refused");
        Console.WriteLine(dir);
    }
}
