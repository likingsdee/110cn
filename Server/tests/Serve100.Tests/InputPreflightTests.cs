using System.Collections;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Host;

namespace Serve100.Tests;

internal static class InputPreflightTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Input precheck missing private inputs fails readonly without runtime side effects",Missing);
        yield return("Synthetic precheck fingerprints never authorize matched client resources or evidence",Synthetic);
        yield return("Input precheck reuses effective local environment and explicit evidence override paths",Priority);
        yield return("Synthetic replaced original manifest cannot self-authorize complete replay evidence",ReplacedManifest);
        yield return("Input precheck actual Host EXE and dotnet CLI catch failures without service startup",Cli);
    }
    internal static IEnumerable<(string,Func<Task>)> WindowsCases()
    {yield return("PRECHECK root and Next BAT from unrelated cwd preserve readonly failure and STOP semantics",Bat);}
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("External complete precheck matches accepted private inputs and all 33 original fixtures readonly",Actual);}

    private static string NewRoot(string name)
    {
        string root=Path.Combine(Program.Work,"input precheck "+name);Directory.CreateDirectory(Path.Combine(root,"config"));
        File.WriteAllText(Path.Combine(root,"config/server.json"),Config().ToJsonString());return root;
    }
    private static JsonObject Config()=>new()
    {
        ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=7001,["GamePort"]=10019},
        ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=true,["ClientDirectory"]="external Synthetic client",["Launcher"]="external Synthetic launcher.exe",["ChannelScript"]="external Synthetic channel.etc"},
        ["Resources"]=new JsonObject{["Pvf"]="external Synthetic server.pvf",["ClientProfile"]="external Synthetic profile.json",["Probe"]="synthetic/preflight.tbl"},
        ["Verification"]=new JsonObject{["EvidenceRoot"]="external Synthetic evidence"},
        ["Storage"]=new JsonObject{["Database"]="runtime/data/never-create.db"},
        ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/never-create.jsonl"},
        ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/stop input check.request"}
    };
    private static void PopulateSynthetic(string root)
    {
        string client=Path.Combine(root,"external Synthetic client");Directory.CreateDirectory(client);
        foreach(string name in new[]{"DNF.exe","DNFBase.dll","TenProxy.dll","Script.pvf","sk.dat","dstr.dat","D3DX9_43.dll","fmodex64.dll"})
            File.WriteAllText(Path.Combine(client,name),"Synthetic input: "+name);
        foreach(string name in new[]{"external Synthetic launcher.exe","external Synthetic server.pvf","external Synthetic channel.etc"})
            File.WriteAllText(Path.Combine(root,name),"Synthetic input: "+name);
        File.WriteAllText(Path.Combine(root,"external Synthetic profile.json"),"{\"SyntheticPrivateSentinel\":\"must-never-appear-in-report\"}");
        string evidence=Path.Combine(root,"external Synthetic evidence");Directory.CreateDirectory(evidence);
        File.WriteAllText(Path.Combine(evidence,"fixture-manifest.json"),"[]");
    }
    private static Dictionary<string,(long Bytes,string Hash,long Modified)> Snapshot(string root)=>Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
        .ToDictionary(path=>Path.GetRelativePath(root,path),path=>(new FileInfo(path).Length,Hash(path),File.GetLastWriteTimeUtc(path).Ticks),StringComparer.Ordinal);
    private static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    private static void Unchanged(string root,Dictionary<string,(long Bytes,string Hash,long Modified)> before)
    {
        var after=Snapshot(root);Check.Equal(before.Count,after.Count);
        foreach(var item in before)Check.Equal(item.Value,after[item.Key]);
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")),"Read-only precheck must not create database, stop, ready, cache, launcher bridge or frames");
    }
    private static async Task Missing()
    {
        using var environment=new IsolatedEnvironment();string root=NewRoot("missing");var before=Snapshot(root);
        using var effective=EffectiveConfiguration.Load(root);var result=await InputPreflight.CheckAsync(effective);
        Check.True(!result.Passed);Check.Equal("InputPreflightFailed",result.Outcome);Check.Equal(InputPreflight.BaselineCommit,result.BaselineCommit);
        Check.True(result.Files.Where(x=>x.Required).All(x=>x.Outcome=="MissingFile"));
        Check.Equal("OptionalAbsent",result.Files.Single(x=>x.Name=="ClientBackground").Outcome);
        Check.True(result.Checks.Any(x=>x.Name=="CompleteOriginalEvidence" && x.Outcome=="Failed"));
        Unchanged(root,before);
        File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
        { ["Gameplay"]=new JsonObject{["ClientDirectory"]="",["Launcher"]=""},["Verification"]=new JsonObject{["EvidenceRoot"]=""} }.ToJsonString());
        before=Snapshot(root);using var unset=EffectiveConfiguration.Load(root);var absent=await InputPreflight.CheckAsync(unset);
        Check.Equal("MissingConfiguration",absent.Files.Single(x=>x.Name=="Client").Outcome);
        Check.Equal("MissingConfiguration",absent.Files.Single(x=>x.Name=="EvidenceManifest").Outcome);
        Check.True(absent.Pending.Any(x=>x.Contains("Complete original replay",StringComparison.Ordinal)));Unchanged(root,before);
    }
    private static async Task Synthetic()
    {
        using var environment=new IsolatedEnvironment();string root=NewRoot("Synthetic");PopulateSynthetic(root);var before=Snapshot(root);
        using var effective=EffectiveConfiguration.Load(root);var result=await InputPreflight.CheckAsync(effective);
        Check.True(!result.Passed);Check.True(!result.Files.Any(x=>x.Outcome=="Matched"));
        foreach(string name in new[]{"Client","ClientBase","ClientProxy","Launcher","ClientProfile","ChannelScript","EvidenceManifest"})
            Check.Equal("VersionMismatch",result.Files.Single(x=>x.Name==name).Outcome);
        foreach(var row in result.Files.Where(x=>x.Name=="ServerPvf" || x.Name.StartsWith("ClientCompanion:",StringComparison.Ordinal)))
        {
            Check.Equal("PresentFingerprinted",row.Outcome);Check.Equal("CurrentFingerprintOnly",row.IdentityBasis);
            Check.Equal(Hash(row.Path!),row.Sha256);Check.Equal(0,row.ExpectedSha256.Count);
        }
        Check.Equal("SkippedInputFailure",result.Checks.Single(x=>x.Name=="ReadonlyResourcePreparation").Outcome);
        Check.True(!JsonSerializer.Serialize(result).Contains("must-never-appear-in-report",StringComparison.Ordinal));Unchanged(root,before);
        // Edited client and server PVFs are not a fixed cohort. Fingerprints
        // record current bytes only; absence/empty files remain failures.
        foreach(string path in new[]{effective.PvfPath,Path.Combine(root,"external Synthetic client/Script.pvf")})
            File.AppendAllText(path," edited PVF");
        before=Snapshot(root);var edited=await InputPreflight.CheckAsync(effective);
        foreach(string name in new[]{"ServerPvf","ClientCompanion:Script.pvf"})
        {
            var row=edited.Files.Single(x=>x.Name==name);
            Check.Equal("PresentFingerprinted",row.Outcome);Check.Equal(0,row.ExpectedSha256.Count);
            Check.True(row.Sha256!=result.Files.Single(x=>x.Name==name).Sha256);
        }
        Unchanged(root,before);
        foreach(string path in new[]{effective.PvfPath,Path.Combine(root,"external Synthetic client/Script.pvf")})
            File.WriteAllBytes(path,[]);
        before=Snapshot(root);var emptyPvfs=await InputPreflight.CheckAsync(effective);
        foreach(string name in new[]{"ServerPvf","ClientCompanion:Script.pvf"})
            Check.Equal("EmptyFile",emptyPvfs.Files.Single(x=>x.Name==name).Outcome);
        Unchanged(root,before);
        File.WriteAllBytes(Path.Combine(root,"external Synthetic client/sk.dat"),[]);before=Snapshot(root);
        var empty=await InputPreflight.CheckAsync(effective);Check.Equal("EmptyFile",empty.Files.Single(x=>x.Name=="ClientCompanion:sk.dat").Outcome);Unchanged(root,before);
    }
    private static async Task Priority()
    {
        using var environment=new IsolatedEnvironment();string root=NewRoot("priority");
        File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
        { ["Gameplay"]=new JsonObject{["ClientDirectory"]="local Synthetic client",["Launcher"]="local Synthetic launcher.exe",["ChannelScript"]="local Synthetic channel.etc"},
          ["Resources"]=new JsonObject{["Pvf"]="local Synthetic resource.pvf",["ClientProfile"]="local Synthetic profile.json"},
          ["Verification"]=new JsonObject{["EvidenceRoot"]="local Synthetic evidence"} }.ToJsonString());
        using(var local=EffectiveConfiguration.Load(root))
        {
            var r=await InputPreflight.CheckAsync(local);Check.Equal(Path.GetFullPath("local Synthetic client/DNF.exe",root),r.Files.Single(x=>x.Name=="Client").Path);
            Check.Equal(local.PvfPath,r.Files.Single(x=>x.Name=="ServerPvf").Path);Check.Equal(local.ClientProfilePath,r.Files.Single(x=>x.Name=="ClientProfile").Path);
            Check.Equal(Path.GetFullPath("local Synthetic evidence",root),r.EvidenceRoot);
        }
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory","env Synthetic client");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__Launcher","env Synthetic launcher.exe");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Resources__Pvf","env Synthetic resource.pvf");
        Environment.SetEnvironmentVariable("SERVE100_NEXT_Verification__EvidenceRoot","env Synthetic evidence");
        var before=Snapshot(root);using var effective=EffectiveConfiguration.Load(root);var result=await InputPreflight.CheckAsync(effective,"explicit Synthetic evidence");
        Check.Equal(Path.GetFullPath("env Synthetic client/DNF.exe",root),result.Files.Single(x=>x.Name=="Client").Path);
        Check.Equal(Path.GetFullPath("env Synthetic launcher.exe",root),result.Files.Single(x=>x.Name=="Launcher").Path);
        Check.Equal(effective.PvfPath,result.Files.Single(x=>x.Name=="ServerPvf").Path);
        Check.Equal(Path.GetFullPath("explicit Synthetic evidence",root),result.EvidenceRoot);Unchanged(root,before);
    }
    private static async Task ReplacedManifest()
    {
        using var environment=new IsolatedEnvironment();string root=NewRoot("Synthetic forged manifest");PopulateSynthetic(root);
        string evidence=Path.Combine(root,"external Synthetic evidence"),file=Path.Combine(evidence,"Synthetic.bin");File.WriteAllText(file,"Synthetic original replacement");
        File.WriteAllText(Path.Combine(evidence,"fixture-manifest.json"),JsonSerializer.Serialize(new[]{new {path="Synthetic.bin",sha256=Hash(file),bytes=new FileInfo(file).Length}}));
        var before=Snapshot(root);using var effective=EffectiveConfiguration.Load(root);var result=await InputPreflight.CheckAsync(effective);
        Check.Equal("VersionMismatch",result.Files.Single(x=>x.Name=="EvidenceManifest").Outcome);
        Check.True(!result.Passed && !result.Files.Any(x=>x.Name=="Evidence:Synthetic.bin"),"An unanchored manifest must not authorize supplied replacement samples");
        Unchanged(root,before);
    }
    private static async Task Cli()
    {
        string root=NewRoot("CLI Synthetic");PopulateSynthetic(root);var before=Snapshot(root);
        string configuration=Program.Build.Source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
        string output=Path.Combine(Program.Root,"artifacts/bin/Serve100.Host",configuration),dll=Path.Combine(output,"Serve100.Host.dll");
        foreach(bool direct in new[]{false,true})
        {
            string command=direct?Path.Combine(output,OperatingSystem.IsWindows()?"Serve100.Host.exe":"Serve100.Host"):"dotnet";
            string[] args=direct?["--root",root,"--check-inputs","--evidence-root","explicit missing evidence"]:[dll,"--root",root,"--check-inputs","--evidence-root","explicit missing evidence"];
            var actual=await Run(command,args);Check.Equal(1,actual.Exit);Check.Equal("",actual.Error);
            using var report=JsonDocument.Parse(actual.Output);Check.Equal("InputPreflightFailed",report.RootElement.GetProperty("Outcome").GetString());
            Check.Equal(Path.GetFullPath("explicit missing evidence",root),report.RootElement.GetProperty("EvidenceRoot").GetString());Unchanged(root,before);
        }
        foreach(string[] args in new[]{new[]{dll,"--root",root,"--check-inputs","--request-stop"},new[]{dll,"--root",root,"--check-inputs","--prepare-client"},new[]{dll,"--root",root,"--evidence-root","missing"},new[]{dll,"--root",root,"--check-inputs","--evidence-root"}})
        {
            var invalid=await Run("dotnet",args);Check.Equal(1,invalid.Exit);Check.Equal("",invalid.Output);
            using var error=JsonDocument.Parse(invalid.Error);Check.Equal("StartupOrShutdownFailed",error.RootElement.GetProperty("Outcome").GetString());Unchanged(root,before);
        }
    }
    private static async Task<(int Exit,string Output,string Error)> Run(string command,string[] args)
    {
        var start=new ProcessStartInfo(command){WorkingDirectory=Program.Work,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string key in start.Environment.Keys.Where(x=>x.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())start.Environment.Remove(key);
        foreach(string arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start) ?? throw new InvalidOperationException("Cannot execute actual Host precheck");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        string prefix=Path.Combine(Program.Work,"input-precheck-cli",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
        bool completed=false;
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));completed=true;}
        finally
        {
            if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            await File.WriteAllTextAsync(prefix+".stdout.log",await stdout);await File.WriteAllTextAsync(prefix+".stderr.log",await stderr);
            await File.WriteAllTextAsync(prefix+".json",JsonSerializer.Serialize(new {Command=command,Arguments=args,Completed=completed,Exit=process.ExitCode,Stdout=prefix+".stdout.log",Stderr=prefix+".stderr.log",ClientUI="NOT_OBSERVED"}));
        }
        return(process.ExitCode,await stdout,await stderr);
    }
    private static async Task Bat()
    {
        string fixture=Path.Combine(Path.GetTempPath(),"Next precheck "+Guid.NewGuid().ToString("N")),next=Path.Combine(fixture,"Server"),cwd=Path.Combine(fixture,"unrelated cwd");
        Directory.CreateDirectory(Path.Combine(next,"config"));Directory.CreateDirectory(cwd);File.WriteAllText(Path.Combine(next,"config/server.json"),Config().ToJsonString());
        BatTests.CopyHost(next);
        string repository=Path.GetFullPath("..",Program.Root);
        string commands=Path.Combine(fixture,"Tool","Commands");Directory.CreateDirectory(commands);
        File.Copy(Path.Combine(repository,"Tool","Commands","PRECHECK_INPUTS.bat"),Path.Combine(commands,"PRECHECK_INPUTS.bat"));
        foreach(string file in new[]{"PRECHECK_INPUTS.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,file),Path.Combine(next,file));
        bool completed=false;
        try
        {
            var before=Snapshot(next);
            foreach(string entry in new[]{Path.Combine(commands,"PRECHECK_INPUTS.bat"),Path.Combine(next,"PRECHECK_INPUTS.bat")})
            {
                var result=await BatTests.ExitWithOutput(entry,"--evidence-root \"explicit Synthetic evidence\"",cwd);
                Check.Equal(1,result.Exit);Check.Equal("",result.Error);using var report=JsonDocument.Parse(result.Output);
                Check.Equal(Path.GetFullPath(next),report.RootElement.GetProperty("Root").GetString());
                Check.Equal(Path.GetFullPath("explicit Synthetic evidence",next),report.RootElement.GetProperty("EvidenceRoot").GetString());Unchanged(next,before);
            }
            Check.Equal(0,await BatTests.Exit(Path.Combine(next,"STOP_SERVER.bat"),"",cwd));
            Check.Equal("stop\n",File.ReadAllText(Path.Combine(next,"runtime/requests/stop input check.request")));
            Check.True(!Directory.Exists(Path.Combine(next,"runtime/data")) && !Directory.Exists(Path.Combine(next,"runtime/logs")) && !File.Exists(ClientLaunchPreparation.ReadyPath(next)));
            completed=true;
        }
        finally
        {
            File.WriteAllText(Path.Combine(Program.Work,"input-precheck-bat.json"),JsonSerializer.Serialize(new {Root=fixture,Next=next,Completed=completed,ClientUI="NOT_OBSERVED"}));
            if(completed)
            {
                string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(!Path.GetFullPath(fixture).StartsWith(temp,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(fixture).StartsWith("Next precheck ",StringComparison.Ordinal))
                    throw new InvalidOperationException("Refusing to clean outside the owned precheck sandbox");
                Directory.Delete(fixture,recursive:true);
            }
        }
    }
    private static async Task Actual()
    {
        Check.True(!string.IsNullOrWhiteSpace(Program.ExternalFixtures),"Full precheck needs the explicit original evidence root");
        using var effective=EffectiveConfiguration.Load(Program.Root);var result=await InputPreflight.CheckAsync(effective,Program.ExternalFixtures);
        await File.WriteAllTextAsync(Path.Combine(Program.Work,"actual-private-input-precheck.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        Check.True(result.Passed,"Actual complete private input precheck failed; see actual-private-input-precheck.json");
        Check.Equal(33,result.Files.Count(x=>x.Name.StartsWith("Evidence",StringComparison.Ordinal)));
        Check.True(result.Files.Where(x=>x.Name.StartsWith("Evidence",StringComparison.Ordinal)).All(x=>x.Outcome=="Matched"));
        Check.Equal("Passed",result.Checks.Single(x=>x.Name=="ReadonlyResourcePreparation").Outcome);
        foreach(var row in result.Files.Where(x=>x.Outcome is "Matched" or "PresentFingerprinted"))Check.Equal(row.Sha256,Hash(row.Path!));
        // Reuse the actual matched files through effective configuration, but name
        // an absent archive resource. This must retain file rows and a structured
        // resource failure without constructing a service or touching the inputs.
        using var environment=new IsolatedEnvironment();string isolated=NewRoot("actual resources wrong probe readonly");
        File.WriteAllText(Path.Combine(isolated,"config/local.json"),new JsonObject
        {
            ["Gameplay"]=new JsonObject
            {
                ["ClientDirectory"]=Path.GetFullPath(effective.Settings["Gameplay:ClientDirectory"]!,effective.Root),
                ["Launcher"]=Path.GetFullPath(effective.Settings["Gameplay:Launcher"]!,effective.Root),
                ["ChannelScript"]=Path.GetFullPath(effective.Settings["Gameplay:ChannelScript"]!,effective.Root)
            },
            ["Resources"]=new JsonObject{["Pvf"]=effective.PvfPath,["ClientProfile"]=effective.ClientProfilePath,["Probe"]="synthetic-precheck/definitely-absent-7f-resource.tbl"}
        }.ToJsonString());
        var before=Snapshot(isolated);using var invalid=EffectiveConfiguration.Load(isolated);
        var rejected=await InputPreflight.CheckAsync(invalid,Program.ExternalFixtures);
        await File.WriteAllTextAsync(Path.Combine(Program.Work,"actual-private-input-precheck-wrong-probe.json"),JsonSerializer.Serialize(rejected,new JsonSerializerOptions{WriteIndented=true}));
        Check.True(!rejected.Passed);Check.Equal(result.Files.Count,rejected.Files.Count);
        foreach(string name in new[]{"Client","ClientBase","ClientProxy","Launcher","ClientProfile","ChannelScript","EvidenceManifest"})
            Check.Equal("Matched",rejected.Files.Single(x=>x.Name==name).Outcome);
        Check.Equal("PresentFingerprinted",rejected.Files.Single(x=>x.Name=="ServerPvf").Outcome);
        Check.Equal("Failed",rejected.Checks.Single(x=>x.Name=="ReadonlyResourcePreparation").Outcome);
        Check.Equal(nameof(FileNotFoundException),rejected.Checks.Single(x=>x.Name=="ReadonlyResourcePreparation").Error);
        Check.Equal("Passed",rejected.Checks.Single(x=>x.Name=="CompleteOriginalEvidence").Outcome);
        Unchanged(isolated,before);
        // A passed precheck establishes inputs only; it neither launches nor observes the client.
    }
    internal sealed class IsolatedEnvironment : IDisposable
    {
        private readonly Dictionary<string,string?> _saved=[];
        public IsolatedEnvironment()
        {
            foreach(DictionaryEntry row in Environment.GetEnvironmentVariables())
            {
                string key=(string)row.Key;if(!key.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase))continue;
                _saved[key]=row.Value?.ToString();Environment.SetEnvironmentVariable(key,null);
            }
        }
        public void Dispose()
        {
            foreach(DictionaryEntry row in Environment.GetEnvironmentVariables())
            {string key=(string)row.Key;if(key.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase))Environment.SetEnvironmentVariable(key,null);}
            foreach(var row in _saved)Environment.SetEnvironmentVariable(row.Key,row.Value);
        }
    }
}
