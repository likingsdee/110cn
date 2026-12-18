using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Tests;

internal sealed record ArtifactIdentity(string Project, string File, long Bytes, string Sha256, string AssemblyVersion, string? InformationalVersion);
internal sealed record RuntimeIdentity(string Framework, string Version, string OsArchitecture, string ProcessArchitecture);
internal sealed record BuildReport(JsonElement Source, bool VerifiedSolutionBuild, IReadOnlyList<ArtifactIdentity> Assemblies,
    IReadOnlyList<ArtifactIdentity> HostOutputAssemblies, RuntimeIdentity Runtime);

internal static class BuildIdentity
{
    internal static BuildReport Capture()
    {
        using var metadata=JsonDocument.Parse(CompiledBuildIdentity.Json);
        var source=metadata.RootElement.Clone();
        bool verified=false;
        string receipt=Path.Combine(AppContext.BaseDirectory,"build-verified.json");
        if(File.Exists(receipt))
        {
            using var completed=JsonDocument.Parse(File.ReadAllText(receipt));
            var value=completed.RootElement;
            verified=value.TryGetProperty("SchemaVersion",out var schema) && schema.GetInt32()==2
                && value.GetProperty("VerifiedAfterBuild").GetBoolean()
                && value.GetProperty("BuildId").GetString()==source.GetProperty("BuildId").GetString()
                && value.GetProperty("SourceDigest").GetString()==source.GetProperty("SourceDigest").GetString()
                && value.GetProperty("SourceCommit").GetString()==source.GetProperty("SourceCommit").GetString()
                && value.GetProperty("SourceTree").GetString()==source.GetProperty("SourceTree").GetString()
                && value.GetProperty("RepoRelativeFramework").GetString()==source.GetProperty("RepoRelativeFramework").GetString()
                && value.GetProperty("RepoDirty").GetBoolean()==source.GetProperty("RepoDirty").GetBoolean()
                && value.GetProperty("FrameworkDirty").GetBoolean()==source.GetProperty("FrameworkDirty").GetBoolean()
                && value.GetProperty("RepositoryCommitVerified").GetBoolean()
                && value.GetProperty("FrameworkSourceVerified").GetBoolean();
        }
        var assemblies=new List<ArtifactIdentity>();var hostAssemblies=new List<ArtifactIdentity>();
        foreach(string project in new[]{"Serve100.Host","Serve100.Protocol","Serve100.Game","Serve100.Infrastructure","Serve100.Tests"})
        {
            string name=project+".dll",path=Path.Combine(AppContext.BaseDirectory,name);
            assemblies.Add(Describe(project,name,path));
            if(project!="Serve100.Tests")
            {
                string configuration=source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
                string hostPath=Path.Combine(Program.Root,"artifacts","bin","Serve100.Host",configuration,name);
                hostAssemblies.Add(Describe(project,name,hostPath));
            }
        }
        return new(source,verified,assemblies,hostAssemblies,new(RuntimeInformation.FrameworkDescription,Environment.Version.ToString(),
            RuntimeInformation.OSArchitecture.ToString(),RuntimeInformation.ProcessArchitecture.ToString()));
    }

    private static ArtifactIdentity Describe(string project,string name,string path)
    {
        byte[] bytes=File.ReadAllBytes(path);var version=FileVersionInfo.GetVersionInfo(path);
        return new(project,name,bytes.LongLength,Convert.ToHexString(SHA256.HashData(bytes)),
            AssemblyName.GetAssemblyName(path).Version?.ToString() ?? "",version.ProductVersion);
    }

    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Compiled source identity and five assembly hashes are recorded",()=>
        {
            var build=Program.Build;
            Check.Equal(2,build.Source.GetProperty("SchemaVersion").GetInt32());
            Check.Equal("FrameworkFiles",build.Source.GetProperty("SourceDigestScope").GetString());
            Check.True(!string.IsNullOrEmpty(build.Source.GetProperty("RepoRelativeFramework").GetString()));
            Check.Equal(build.Source.GetProperty("Dirty").GetBoolean(),build.Source.GetProperty("RepoDirty").GetBoolean());
            foreach(var file in build.Source.GetProperty("SourceFiles").EnumerateArray())
            {
                string path=file.GetProperty("Path").GetString()!;
                bool linkedImport = path.StartsWith("../Tool/LegacySqliteImport/PublishedSqlite/", StringComparison.Ordinal)
                    && !path["../Tool/LegacySqliteImport/PublishedSqlite/".Length..].Contains('/');
                Check.True(!Path.IsPathRooted(path) && (!path.StartsWith("../", StringComparison.Ordinal) || linkedImport),
                    "Source path must be relative to the framework or an explicitly linked import source");
                Check.Equal(file.GetProperty("Exists").GetBoolean(),file.GetProperty("Sha256").ValueKind==JsonValueKind.String);
            }
            Check.Equal("net10.0",build.Source.GetProperty("TargetFramework").GetString());
            Check.True(build.Source.GetProperty("SdkVersion").GetString()!.StartsWith("10.",StringComparison.Ordinal));
            Check.Equal(64,build.Source.GetProperty("SourceDigest").GetString()!.Length);
            Check.Equal(build.Source.GetProperty("SourceFileCount").GetInt32(),build.Source.GetProperty("SourceFiles").GetArrayLength());
            Check.True(build.Source.GetProperty("SourceFileCount").GetInt32()>20);
            if(build.Source.GetProperty("SourceCommit").ValueKind==JsonValueKind.String)
            {
                Check.True(build.Source.GetProperty("SourceCommit").GetString()!.Length is 40 or 64);
                Check.True(build.Source.GetProperty("SourceTree").GetString()!.Length is 40 or 64);
            }
            else Check.True(build.Source.GetProperty("Dirty").GetBoolean(),"An unborn repository cannot be marked clean");
            Check.Equal(5,build.Assemblies.Count);
            foreach(var dll in build.Assemblies)
            {
                Check.True(dll.Bytes>0);Check.Equal(64,dll.Sha256.Length);
                Check.Equal(dll.Sha256,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,dll.File)))));
            }
            Check.Equal(4,build.HostOutputAssemblies.Count);
            foreach(var host in build.HostOutputAssemblies)
            {
                var referenced=build.Assemblies.Single(x=>x.Project==host.Project);
                Check.Equal(referenced.Sha256,host.Sha256);
                Check.Equal(referenced.Bytes,host.Bytes);
            }
            if(build.Source.GetProperty("SourceBoundary").GetString()=="FrozenBeforeSolutionBuild")
                Check.True(build.VerifiedSolutionBuild,"BUILD.bat must verify the frozen source after compilation");
            return Task.CompletedTask;
        });
        yield return("Subdirectory build identity scopes tracked untracked deleted files and parent Git state",RepositoryScope);
    }

    private static async Task RepositoryScope()
    {
        string repo=Path.Combine(Program.Work,"identity parent repo with spaces");
        string framework=Path.Combine(repo,"Server100","Server"),outputs=Path.Combine(framework,"artifacts");
        Directory.CreateDirectory(Path.Combine(framework,"nested"));Directory.CreateDirectory(outputs);
        void Write(string path,string value) => File.WriteAllText(path,value,new UTF8Encoding(false));
        Write(Path.Combine(repo,"outside.txt"),"outside original\n");
        Write(Path.Combine(framework,".gitignore"),"artifacts/\n");
        Write(Path.Combine(framework,"tracked.cs"),"class Tracked {}\n");
        Write(Path.Combine(framework,"nested","keep.cs"),"class Keep {}\n");
        async Task<string> Git(params string[] arguments)
        {
            // This fixture intentionally preserves the checkout's full path depth.
            // Enable Windows long paths for init too, before its local config exists.
            // Git for Windows 2.48.1 can fail while renaming loose objects beyond
            // MAX_PATH. Its supported hard-link creation keeps the same object
            // directory and succeeds there; scope this choice to the fixture.
            string[] isolatedArguments=OperatingSystem.IsWindows()
                ? new[]{"-c","core.longpaths=true","-c","core.createObject=link"}.Concat(arguments).ToArray() : arguments;
            var result=await Process("git",repo,isolatedArguments);
            if(result.Exit!=0)throw new InvalidOperationException("Synthetic repository git failed: "+result.Error+result.Output);
            return result.Output.Trim();
        }
        await Git("init","--initial-branch=main");
        // Child identity scripts run Git themselves; only this disposable repo
        // needs the setting. Never change the user's or the real repo's config.
        if(OperatingSystem.IsWindows())await Git("config","--local","core.longpaths","true");
        await Git("config","user.name","Serve100 local test");await Git("config","user.email","framework-tests@example.invalid");
        await Git("config","core.autocrlf","false");await Git("add",".");await Git("commit","-m","Synthetic identity fixture");
        string script=Path.Combine(Program.Root,"Tool","BuildIdentity.ps1"),sdk=Program.Build.Source.GetProperty("SdkVersion").GetString()!;
        string shell=OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe")
            : "pwsh";
        Task<(int Exit,string Output,string Error)> Script(params string[] arguments) => Process(shell,repo,
            new[]{"-NoProfile","-ExecutionPolicy","Bypass","-File",script}.Concat(arguments).ToArray());
        async Task<JsonElement> Capture(string name)
        {
            string path=Path.Combine(outputs,name+".json");
            var result=await Script("-Mode","Capture","-Root",framework,"-Output",path,"-SdkVersion",sdk);
            Check.True(result.Exit==0,"Synthetic identity capture failed: "+result.Error+result.Output);
            using var data=JsonDocument.Parse(await File.ReadAllTextAsync(path));return data.RootElement.Clone();
        }
        Task<(int Exit,string Output,string Error)> Verify(string name) => Script("-Mode","Verify","-Root",framework,
            "-SnapshotPath",Path.Combine(outputs,name+".json"),"-Output",Path.Combine(outputs,name+".receipt.json"));
        var initial=await Capture("initial");
        Check.Equal(2,initial.GetProperty("SchemaVersion").GetInt32());
        Check.Equal("Server100/Server",initial.GetProperty("RepoRelativeFramework").GetString());
        Check.Equal(await Git("rev-parse","HEAD"),initial.GetProperty("SourceCommit").GetString());
        Check.Equal(await Git("rev-parse","HEAD^{tree}"),initial.GetProperty("SourceTree").GetString());
        Check.True(!initial.GetProperty("RepoDirty").GetBoolean() && !initial.GetProperty("FrameworkDirty").GetBoolean());
        Check.Equal(".gitignore,nested/keep.cs,tracked.cs",string.Join(',',initial.GetProperty("SourceFiles").EnumerateArray().Select(x=>x.GetProperty("Path").GetString())));
        Check.Equal(0,(await Verify("initial")).Exit);

        Write(Path.Combine(repo,"outside.txt"),"outside changed\n");Write(Path.Combine(repo,"outside untracked.txt"),"outside untracked\n");
        var outside=await Capture("outside");
        Check.Equal(initial.GetProperty("SourceDigest").GetString(),outside.GetProperty("SourceDigest").GetString());
        Check.True(outside.GetProperty("RepoDirty").GetBoolean() && outside.GetProperty("Dirty").GetBoolean());
        Check.True(!outside.GetProperty("FrameworkDirty").GetBoolean());Check.Equal(0,outside.GetProperty("FrameworkGitStatus").GetArrayLength());
        Check.Equal(0,(await Verify("outside")).Exit);
        var dirtyTransition=await Verify("initial");Check.Equal(1,dirtyTransition.Exit);
        Check.True(dirtyTransition.Error.Contains("Repository dirty state changed",StringComparison.Ordinal));

        Write(Path.Combine(framework,"tracked.cs"),"class Tracked { int Changed; }\n");
        var changed=await Verify("outside");Check.Equal(1,changed.Exit);
        Check.True(changed.Error.Contains("Framework source changed",StringComparison.Ordinal));
        var inside=await Capture("inside");
        Check.True(inside.GetProperty("FrameworkDirty").GetBoolean());
        Check.True(outside.GetProperty("SourceDigest").GetString()!=inside.GetProperty("SourceDigest").GetString());
        File.Delete(Path.Combine(framework,"nested","keep.cs"));Write(Path.Combine(framework,"new untracked.cs"),"class NewUntracked {}\n");
        Directory.CreateDirectory(Path.Combine(repo,"Server100","ServerSibling"));
        Write(Path.Combine(repo,"Server100","ServerSibling","excluded.cs"),"class Excluded {}\n");
        var deleted=await Capture("deleted");var paths=deleted.GetProperty("SourceFiles").EnumerateArray().ToArray();
        Check.Equal(4,paths.Length);Check.True(paths.Any(x=>x.GetProperty("Path").GetString()=="new untracked.cs" && x.GetProperty("Exists").GetBoolean()));
        var missing=paths.Single(x=>x.GetProperty("Path").GetString()=="nested/keep.cs");
        Check.True(!missing.GetProperty("Exists").GetBoolean());Check.Equal(JsonValueKind.Null,missing.GetProperty("Sha256").ValueKind);
        Check.True(!paths.Any(x=>x.GetProperty("Path").GetString()!.Contains("outside",StringComparison.Ordinal) || x.GetProperty("Path").GetString()!.Contains("ServerSibling",StringComparison.Ordinal)));
        Check.True(inside.GetProperty("SourceDigest").GetString()!=deleted.GetProperty("SourceDigest").GetString());
        Check.Equal(0,(await Verify("deleted")).Exit);
        Write(Path.Combine(outputs,"ignored scratch.txt"),"ignored output\n");Check.Equal(0,(await Verify("deleted")).Exit);
        await Git("add","-A");await Git("commit","-m","Synthetic scoped source update");
        var committed=await Capture("committed");
        Write(Path.Combine(repo,"outside.txt"),"outside-only new commit\n");await Git("add","outside.txt");await Git("commit","-m","Synthetic parent-only update");
        var parentCommit=await Capture("parent-commit");
        Check.Equal(committed.GetProperty("SourceDigest").GetString(),parentCommit.GetProperty("SourceDigest").GetString());
        Check.True(committed.GetProperty("SourceCommit").GetString()!=parentCommit.GetProperty("SourceCommit").GetString());
        var identityChanged=await Verify("committed");Check.Equal(1,identityChanged.Exit);
        Check.True(identityChanged.Error.Contains("Repository commit identity changed",StringComparison.Ordinal));
        Check.True(!parentCommit.GetProperty("RepoDirty").GetBoolean() && !parentCommit.GetProperty("FrameworkDirty").GetBoolean());
    }

    private static async Task<(int Exit,string Output,string Error)> Process(string executable,string cwd,params string[] arguments)
    {
        var start=new ProcessStartInfo(executable){WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,
            WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string argument in arguments)start.ArgumentList.Add(argument);
        using var process=System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Cannot start identity test helper");
        Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));}
        finally {if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
        return(process.ExitCode,await output,await error);
    }
}
