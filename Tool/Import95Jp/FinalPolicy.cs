using System.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private const string FinalVersion="95jp-release/v1";
    private const string ExcludedTitle="Excluded by release rules: title";
    private const string ExcludedStack="Excluded by release rules: non-equipment stack";
    private static bool FinalKind(int kind)=>kind is 1 or 5 or 6 or 8 or 11 or 12 or 14;
    private static byte FinalLevel(byte level,byte amplificationType)=>
        (amplificationType&0x7f)!=0&&level>12?(byte)12:level;

    // 仅在原 ID 和路径均无对应项时使用。限定到已核对的两版模板，不能按同名批量替换。
    private static uint ReviewedTemplate(uint id) => id switch
    {
        196386=>400360007, // 狄瑞吉的纹章，属性使用 110 模板
        112555027=>412550190,112565027=>412560116,112575027=>412570082,112525027=>412520108,
        112505027=>412500149,112535027=>412530100,112515027=>412510123,112545027=>412540124, // 冰凌天下
        104555000=>104550613,104565000=>104560777,104575000=>104570542,104525000=>104520594,
        104505000=>104500808,104515000=>104510965,104535000=>104530541,104545000=>104540726, // 铁血战将
        761200979=>406550295,761200999=>406560204,761201019=>406570159,761200918=>406520200,
        761200880=>406500251,761200939=>406530182,761200900=>406510219,761200956=>406540224, // 精灵魔导士
        761105005=>415550451,761105050=>415560366,761105095=>415570337,761104869=>415520370,
        761104779=>415500410,761104914=>415530361,761104824=>415510377,761104959=>415540382, // 跨凤乘鸾
        412580290=>412580091,761201036=>406580085, // 同属性同外观的多份皮肤取最小编号
        333300095=>101590100,333300093=>101590912,333300094=>101590656,401590371=>101590089, // 光环
        700043395=>112600022, // 复古魔剑
        _=>0
    };

    private static bool SameReleaseTemplate(GiftResourceScript before,GiftResourceScript after)
    {
        string type=before.Section("equipment type");
        if(before.Section("name").Length==0||before.Section("usable job").Length==0||
            !new[]{"name","equipment type","usable job","animation job","variation","equipment ani script","layer variation"}
                .All(key=>Values(before,key).SequenceEqual(Values(after,key)))||after.Section("usable period").Length!=0)
            return false;
        if(type.Contains("[charm]")||type.Contains("[aurora avatar]"))
        {
            static string Icon(GiftResourceScript script)=>script.Section("icon")
                .Replace("95jp_import115/","").Replace("95jp_import20261108/","");
            return Icon(before).Length>0&&Icon(before).Equals(Icon(after),StringComparison.OrdinalIgnoreCase);
        }
        if(!type.Contains(" avatar]")||!Values(before,"variation").Any(v=>v.Length>0))return false;
        if(!type.Contains("[skin avatar]")&&(before.Section("grade")!=after.Section("grade")||
            before.Section("rarity")!=after.Section("rarity")))return false;
        return true;
        static IEnumerable<string> Values(GiftResourceScript s,string key)=>s.Fields.Where(f=>f.Name==key).Select(f=>f.Value);
    }

    private static void FinalPolicySelfTest()
    {
        if(MySqlReleaseInitialization.InitialAccountCera!=1_000_000||
            !Enumerable.Range(0,16).Where(FinalKind).SequenceEqual([1,5,6,8,11,12,14])||
            FinalLevel(13,0)!=13||FinalLevel(11,1)!=11||FinalLevel(12,2)!=12||
            FinalLevel(13,3)!=12||FinalLevel(20,4)!=12||FinalLevel(16,0x81)!=12)
            throw new InvalidDataException("Unexpected release wallet, item or amplification policy");
        Console.WriteLine("PASS release item allowlist, enhancement vs amplification and new-account Cera");
    }

    // Windows 便携实例只用于独立候选库。先用同一组受限端点参数核对实例和库，再执行备份。
    private static async Task BackupLocalCandidate(Profile profile,uint port,string path,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows()||!profile.Database.StartsWith("dnf110_import95_",StringComparison.Ordinal)||
            profile.LocalMySqlBin is not {} bin||!Path.IsPathFullyQualified(bin)||
            profile.LocalClientFile is not {} config||!Path.IsPathFullyQualified(config)||!File.Exists(config))
            throw new InvalidDataException("Local candidate backup requires an explicit Windows MySQL bin and client file");
        string[] endpoint=["--defaults-file="+config,"--protocol=tcp","--host=127.0.0.1","--port="+port,"--ssl-mode=REQUIRED"];
        string identity=await RunSkillStyleProcess(Path.Combine(bin,"mysql.exe"),
            [..endpoint,"-N","-B",profile.Database,"-e","SELECT @@server_uuid,@@port,DATABASE()"],token);
        if(identity.Trim()!=$"{profile.ServerUuid:D}\t{port}\t{profile.Database}")
            throw new InvalidDataException("Local candidate backup endpoint differs");
        var start=new ProcessStartInfo(Path.Combine(bin,"mysqldump.exe"))
            {RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        foreach(string arg in endpoint)start.ArgumentList.Add(arg);
        foreach(string arg in new[]{"--single-transaction","--skip-lock-tables","--routines","--triggers","--no-tablespaces",
            "--set-gtid-purged=OFF","--hex-blob",profile.Database})start.ArgumentList.Add(arg);
        await RunBackup(start,path,token);
    }
}
