using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed record InputFileCheck(string Name,string Configuration,string? Path,bool Required,string IdentityBasis,
    string Outcome,long? Bytes,string? Sha256,IReadOnlyList<string> ExpectedSha256,string? Error);
public sealed record InputCheck(string Name,string Outcome,string? Error);
public sealed record InputPreflightReport(int Schema,string Outcome,bool Passed,string BaselineCommit,string Policy,
    string Root,string? EvidenceRoot,IReadOnlyList<InputFileCheck> Files,IReadOnlyList<InputCheck> Checks,IReadOnlyList<string> Pending);

/// <summary>Read-only verification of the already accepted private input cohort; never constructs the service host.</summary>
public static class InputPreflight
{
    public const string BaselineCommit="7f33f79ceec144909f5a5f4a3bab8885ea090964";
    public const string EvidenceManifestSha256="3E4EAC61A2B99FF50DDD435C972A66EA0EE30EAE8619660617708CD285B0962D";
    private const string ProfileSha256="DF01E9A78304C92F9F00A6B8C596F3EBADD4F5C5B20D2051A6A5EC019B25305A";
    private const string ChannelSha256="9396598201BE4FD8479E16432CBF136A2529B5DA2785ABE6B3BF6D3359722793";

    public static async Task<InputPreflightReport> CheckAsync(EffectiveConfiguration effective,string? evidenceRootOverride=null,CancellationToken token=default)
    {
        var files=new List<InputFileCheck>();var checks=new List<InputCheck>();var pending=new List<string>();
        var gameplay=effective.Settings.GetSection("Gameplay").Get<LocalEntryOptions>() ?? new();
        string? Resolve(string? value)=>string.IsNullOrWhiteSpace(value)?null:Path.GetFullPath(value,effective.Root);
        string? client=Resolve(gameplay.ClientDirectory),evidence=Resolve(evidenceRootOverride ?? effective.Settings["Verification:EvidenceRoot"]);
        async Task<InputFileCheck> Add(string name,string key,string? path,bool required=true,params string[] expected)
        {
            var row=await ReadFileAsync(name,key,path,required,expected,token);files.Add(row);
            if(row.Outcome=="PresentFingerprinted")pending.Add(name+": historical byte identity is unconfirmed; this check establishes presence and the current fingerprint only");
            return row;
        }
        string? ClientFile(string name)=>client==null?null:Path.Combine(client,name);
        await Add("Client","Gameplay:ClientDirectory/DNF.exe",ClientFile("DNF.exe"),true,"C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B");
        await Add("ClientBase","Gameplay:ClientDirectory/DNFBase.dll",ClientFile("DNFBase.dll"),true,"5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA");
        await Add("ClientProxy","Gameplay:ClientDirectory/TenProxy.dll",ClientFile("TenProxy.dll"),true,"8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3");
        string? launcherPath=Resolve(gameplay.Launcher);
        var launcherIdentity=await ClientSourcePackage.ValidateLauncherAsync(client,launcherPath,token);
        var launcher=await Add("Launcher","Gameplay:Launcher",launcherPath,true,
            launcherIdentity.ExpectedLauncherSha256 ?? ClientLaunchPreparation.MatchingLauncherSha256);
        if(launcherIdentity.SourceBuild && launcherIdentity.Accepted)files[^1]=launcher with {IdentityBasis="VerifiedSourceBuildManifest"};
        checks.Add(new("ClientLauncherIdentity",launcherIdentity.Accepted?"Passed":"Failed",launcherIdentity.Error));
        // These names are required by the matching launcher. Their historical hashes
        // were not sealed in 7f's input receipt, so current fingerprints are not called matched.
        foreach(string name in new[]{"Script.pvf","sk.dat","dstr.dat","D3DX9_43.dll","fmodex64.dll"})
            await Add("ClientCompanion:"+name,"Gameplay:ClientDirectory/"+name,ClientFile(name));
        await Add("ClientBackground","Gameplay:ClientDirectory/AntiCheatExpert/InGame/x64/ACE-PBC-Game64.dll",
            ClientFile("AntiCheatExpert/InGame/x64/ACE-PBC-Game64.dll"),false,
            "712A9CDB6C7F15385F131A66B6C20994EE0898020B59D500324A87DD1036E251",
            "7DA025E622F83A2646293C53FC211EDAE63A59C7A46BDE2FF332EFBA631FDD85");
        var pvf=await Add("ServerPvf","Resources:Pvf",Resolve(effective.Settings["Resources:Pvf"]),true);
        var profile=await Add("ClientProfile","Resources:ClientProfile",effective.ClientProfilePath,true,ProfileSha256);
        var script=await Add("ChannelScript","Gameplay:ChannelScript",Resolve(gameplay.ChannelScript),true,ChannelSha256);
        try
        {
            string? pairedClient=string.IsNullOrWhiteSpace(gameplay.ClientDirectory)?null:Path.GetFullPath(gameplay.ClientDirectory,effective.Root);
            await PvfStartupIntegrity.CheckAsync(effective.PvfPath,pairedClient,effective.Settings["Resources:PvfSha256"],token);
            checks.Add(new("PvfStartupIntegrity","Passed",null));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {checks.Add(new("PvfStartupIntegrity","Failed",ex.Message));}
        await CheckEvidenceAsync(evidence,files,checks,token);
        try
        {
            var server=effective.Settings.GetSection("Server").Get<ServerOptions>() ?? new();server.Validate();
            var modules=effective.Settings.GetSection("TestModules").Get<TestModuleOptions>() ?? new();modules.Validate(server);
            gameplay.Validate(modules.CounterEnabled,server);
            if(!gameplay.LocalAccountEnabled || modules.CounterEnabled || modules.SharedBoundaryEnabled || server.ChannelPort!=7001 || server.GamePort!=10019)
                throw new InvalidOperationException("The accepted launcher requires local entry at 127.0.0.1:7001/10019 with test modules disabled");
            _ = MySqlRuntimeConfiguration.Load(effective.Settings);
            foreach(string key in new[]{"Diagnostics:Frames","Lifecycle:StopFile"})_ = effective.OwnedRuntimePath(key);
            checks.Add(new("LaunchConfiguration","Passed",null));
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or FormatException)
        {checks.Add(new("LaunchConfiguration","Failed",ex.Message));}
        if(pvf.Outcome=="PresentFingerprinted" && profile.Outcome=="Matched" && script.Outcome=="Matched")
        {
            try
            {
                byte[] channel=LocalChannelCatalog.Read(script.Path!).ChannelScript;
                using var provider=new PvfResourceProvider(pvf.Path!,profile.Path!);
                _ = provider.Probe(effective.PvfProbe);
                if(new LocalCharacterTemplates(provider).Prepare()==0 || new LocalTownRoutes(provider).Prepare()==0 || channel.Length==0)
                    throw new InvalidDataException("Accepted resource preparation did not produce character templates and the required local town catalog");
                checks.Add(new("ReadonlyResourcePreparation","Passed",null));
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or JsonException or CryptographicException
                or UnauthorizedAccessException or KeyNotFoundException)
            {checks.Add(new("ReadonlyResourcePreparation","Failed",ex.GetType().Name));}
        }
        else checks.Add(new("ReadonlyResourcePreparation","SkippedInputFailure","Requires a present nonempty PVF and independently matched profile and channel script"));
        // Recheck the exact files after resource preparation and all evidence reads.
        // This is a current read-only observation, not authorization of a future launch.
        bool stable=true;
        foreach(var row in files.Where(row=>row.Outcome is "Matched" or "PresentFingerprinted"))
        {
            var after=await ReadFileAsync(row.Name,row.Configuration,row.Path,row.Required,row.ExpectedSha256,token);
            if(after.Outcome!=row.Outcome || after.Sha256!=row.Sha256 || after.Bytes!=row.Bytes)
            {stable=false;checks.Add(new("InputStable:"+row.Name,"Failed","Input changed or became unreadable during precheck"));}
        }
        checks.Add(new("InputsStableAtCompletion",stable?"Passed":"Failed",null));
        if(launcherIdentity.SourceBuild && launcherIdentity.Accepted)
        {
            var after=await ClientSourcePackage.ValidateLauncherAsync(client,launcherPath,token);
            checks.Add(new("ClientSourcePackageStableAtCompletion",after==launcherIdentity?"Passed":"Failed",
                after==launcherIdentity?null:"Selected source build changed or became unreadable during precheck"));
        }
        if(evidence==null)pending.Add("Complete original replay evidence is missing; public or synthetic fixtures cannot authorize full acceptance");
        pending.Add("Client companion fingerprints establish current presence only; full client package compatibility and client UI are not observed by this precheck");
        bool passed=files.All(row=>row.Outcome is "Matched" or "PresentFingerprinted" || !row.Required && row.Outcome=="OptionalAbsent")
            && checks.All(row=>row.Outcome=="Passed");
        return new(1,passed?"InputsVerified":"InputPreflightFailed",passed,BaselineCommit,
            "Passed means required files exist, historically pinned inputs and original evidence match, the launcher matches the legacy pin or a fully verified paired source build, and readonly server resource preparation succeeds; PVF identity is checked against an optional Resources:PvfSha256 and the configured local client copy; otherwise the server PVF and unpinned companions are fingerprinted without a fixed cohort. PVF format and required resources must still parse. No listening, database, launcher, bridge or resource writes.",
            effective.Root,evidence,files,checks,pending);
    }

    private static async Task<InputFileCheck> ReadFileAsync(string name,string key,string? path,bool required,IReadOnlyList<string> expected,CancellationToken token)
    {
        string basis=expected.Count==0?"CurrentFingerprintOnly":name.StartsWith("Evidence",StringComparison.Ordinal)?"AnchoredOriginalFixtureManifest":"Accepted7fInputOrFixedLauncherSource";
        if(path==null)return new(name,key,null,required,basis,required?"MissingConfiguration":"OptionalAbsent",null,null,expected,null);
        try
        {
            var info=new FileInfo(path);long modified=info.LastWriteTimeUtc.Ticks;
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            long length=stream.Length;string sha=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
            info.Refresh();
            if(info.Length!=length || info.LastWriteTimeUtc.Ticks!=modified)
                return new(name,key,path,required,basis,"ChangedDuringRead",length,sha,expected,"Input changed while being fingerprinted");
            string status=length==0?"EmptyFile":expected.Count==0?"PresentFingerprinted":expected.Contains(sha,StringComparer.Ordinal)?"Matched":"VersionMismatch";
            return new(name,key,path,required,basis,status,length,sha,expected,null);
        }
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException)
        {return new(name,key,path,required,basis,required?"MissingFile":"OptionalAbsent",null,null,expected,null);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {return new(name,key,path,required,basis,"ReadFailed",null,null,expected,ex.GetType().Name);}
    }

    private static async Task CheckEvidenceAsync(string? root,List<InputFileCheck> files,List<InputCheck> checks,CancellationToken token)
    {
        var manifest=await ReadFileAsync("EvidenceManifest","Verification:EvidenceRoot/fixture-manifest.json",
            root==null?null:Path.Combine(root,"fixture-manifest.json"),true,[EvidenceManifestSha256],token);files.Add(manifest);
        if(manifest.Outcome!="Matched")
        {checks.Add(new("CompleteOriginalEvidence","Failed","Explicit anchored 33-file evidence is missing or does not match; no synthetic fallback"));return;}
        try
        {
            if(manifest.Bytes>64*1024)throw new InvalidDataException("Evidence manifest exceeds the read budget");
            byte[] raw=await File.ReadAllBytesAsync(manifest.Path!,token);
            if(raw.Length>64*1024 || Convert.ToHexString(SHA256.HashData(raw))!=EvidenceManifestSha256)
                throw new InvalidDataException("Evidence manifest changed after its initial fingerprint");
            using var json=JsonDocument.Parse(raw);
            if(json.RootElement.ValueKind!=JsonValueKind.Array || json.RootElement.GetArrayLength()!=32)throw new InvalidDataException("Evidence manifest must contain 32 original entries");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in json.RootElement.EnumerateArray())
            {
                string name=item.GetProperty("path").GetString() ?? throw new InvalidDataException("Missing fixture filename");
                if(string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':'])>=0 || !names.Add(name))
                    throw new InvalidDataException("External fixture must be a unique single relative filename");
                string sha=item.GetProperty("sha256").GetString() ?? "";long bytes=item.GetProperty("bytes").GetInt64();
                if(sha.Length!=64 || sha.Any(c=>!char.IsAsciiHexDigit(c)) || bytes<1)throw new InvalidDataException("Invalid original fixture identity");
                var file=await ReadFileAsync("Evidence:"+name,"Verification:EvidenceRoot",Path.Combine(root!,name),true,[sha],token);
                if(file.Outcome=="Matched" && file.Bytes!=bytes)file=file with {Outcome="LengthMismatch"};
                files.Add(file);
            }
            checks.Add(new("CompleteOriginalEvidence",files.Where(x=>x.Name.StartsWith("Evidence",StringComparison.Ordinal)).All(x=>x.Outcome=="Matched")?"Passed":"Failed",null));
        }
        catch(Exception ex) when(ex is IOException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException)
        {checks.Add(new("CompleteOriginalEvidence","Failed",ex.GetType().Name));}
    }
}
