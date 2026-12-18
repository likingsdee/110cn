# Creates a new restricted source schema and restores only to the explicitly
# supplied empty disposable target. Never point this probe at a player profile.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ConfigPath,
    [Parameter(Mandatory)][string]$RehearsalProfilePath,
    [string]$Root='',
    [string]$FixtureAssemblyDirectory=''
)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
if(!$FixtureAssemblyDirectory){$FixtureAssemblyDirectory=Join-Path $Root 'Server/artifacts/bin/Serve100.Tests/release'}
$run=Join-Path $Root ('Work/LocalSaveMySqlTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$references=@('Serve100.Tests','Serve100.Infrastructure','Serve100.Game','Serve100.Protocol','MySqlConnector') | ForEach-Object {
    $path=Join-Path $FixtureAssemblyDirectory ($_+'.dll')
    if(!(Test-Path -LiteralPath $path)){throw 'Build Serve100.Tests Release before running the MySQL save probe.'}
    '<Reference Include="'+$_+'"><HintPath>'+[Security.SecurityElement]::Escape($path)+'</HintPath></Reference>'
}
$link=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LocalSaveManagement.cs'))
[IO.File]::WriteAllText((Join-Path $run 'Probe.csproj'),('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" />'+($references -join '')+'<Compile Include="'+$link+'" Link="LocalSaveManagement.cs" /></ItemGroup></Project>'))
$code=@'
using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using S9A1.LauncherUI;
int checks=0;
void Assert(bool ok,string message){if(!ok)throw new Exception(message);checks++;}
var testAssembly=Assembly.Load("Serve100.Tests");
async Task<object> Invoke(string type,string method,params object?[] parameters){
    var task=(Task)testAssembly.GetType("Serve100.Tests."+type)!.GetMethod(method,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,parameters)!;
    await task;return task.GetType().GetProperty("Result")!.GetValue(task)!;
}
string sourceRoot=Path.Combine(AppContext.BaseDirectory,"isolated source");Directory.CreateDirectory(Path.Combine(sourceRoot,"Tool"));Directory.CreateDirectory(Path.Combine(sourceRoot,"Server","config"));
foreach(string name in new[]{"Local-Run.ps1","Manage-LocalSaves.ps1","Backup-MySql.ps1","Restore-MySqlStandalone.ps1","Build-LocalCandidate.ps1","MySql-BackupNative.ps1","MySql-ReceiptGenerationGuards.ps1","MySql-AssetIdentityGuards.ps1"})
    File.Copy(Path.Combine(args[0],"Tool",name),Path.Combine(sourceRoot,"Tool",name));
Environment.SetEnvironmentVariable("S9A1_MYSQL_TEST_CONFIG",args[1]);
await using var fixture=(IAsyncDisposable)await Invoke("MySqlTestDatabase","CreateAsync",CancellationToken.None);
object factory=fixture.GetType().GetProperty("Factory")!.GetValue(fixture)!;
string sourceSchema=(string)factory.GetType().GetProperty("Database")!.GetValue(factory)!;
var lease=(IAsyncDisposable)await Invoke("MySqlLocalEntryTests","Activate",fixture,(ushort)0);
object initial=await Invoke("PlayerMailTests","New",lease,null);
object Field(object value,string name)=>value.GetType().GetField(name)!.GetValue(value)!;
object store=Field(initial,"Item1");var account=(LocalAccountSnapshot)Field(initial,"Item2");var assets=(LocalAssetsSnapshot)Field(initial,"Item3");
await Invoke("PlayerMailTests","SendCommit",store,account,assets,Field(initial,"Item4"),null,1770000000L);
await lease.DisposeAsync();
using var testConfig=JsonDocument.Parse(File.ReadAllText(args[1]));
var options=new MySqlConnectionStringBuilder(testConfig.RootElement.GetProperty("connectionString").GetString()!){Database=sourceSchema};
Guid instance=testConfig.RootElement.GetProperty("serverUuid").GetGuid();
Guid databaseId;
await using(var db=new MySqlConnection(options.ConnectionString)){await db.OpenAsync();using var command=db.CreateCommand();command.CommandText="SELECT database_id FROM s9a1_storage_state WHERE singleton=1";databaseId=new Guid((byte[])(await command.ExecuteScalarAsync())!);}
using var rehearsal=JsonDocument.Parse(File.ReadAllText(args[2]));var target=rehearsal.RootElement;
string credentials=Path.Combine(sourceRoot,"backup.cnf");
using(var identity=WindowsIdentity.GetCurrent()){
    var security=new FileSecurity();security.SetOwner(identity.User!);security.SetAccessRuleProtection(true,false);security.AddAccessRule(new FileSystemAccessRule(identity.User!,FileSystemRights.FullControl,AccessControlType.Allow));
    using var file=FileSystemAclExtensions.Create(new FileInfo(credentials),FileMode.CreateNew,FileSystemRights.Write,FileShare.None,4096,FileOptions.None,security);
    string Escape(string value)=>value.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\n","\\n").Replace("\r","\\r");
    byte[] content=Encoding.UTF8.GetBytes("[client]\nuser=\""+Escape(options.UserID)+"\"\npassword=\""+Escape(options.Password)+"\"\n");file.Write(content);
}
File.WriteAllText(Path.Combine(sourceRoot,"Server","config","server.json"),JsonSerializer.Serialize(new {Storage=new{Provider="MySql",MySql=new{Database=sourceSchema,DatabaseId=databaseId,ServerUuid=instance,ConnectionStringEnvironmentVariable="S9A1_SAVE_PROBE_RUNTIME"}},Gameplay=new{LocalAccountEnabled=true}}));
var profile=new {Format="S9A1-LocalSaveManagement/v1",MySqlBin=target.GetProperty("bin").GetString(),BackupCredentialsFile=credentials,Rehearsal=new{ServerUuid=target.GetProperty("uuid").GetGuid(),Port=target.GetProperty("port").GetInt32(),Database=target.GetProperty("schema").GetString(),CredentialsFile=target.GetProperty("credentials").GetString()}};
File.WriteAllText(LocalSaveManagement.ProfilePath(sourceRoot),JsonSerializer.Serialize(profile));
var config=LocalSaveManagement.Load(sourceRoot);Assert(config.Problem=="","Fixture maintenance configuration valid");
async Task<(int Code,string Output)> Run(string mode,LocalSaveBackup? backup=null,bool dry=false,string? sha=null){
    var command=LocalSaveManagement.Command(sourceRoot,mode,sha??config.ProfileSha256,backup);
    foreach(string key in command.Environment.Keys.ToArray())if(key.StartsWith("SERVE100_NEXT_",StringComparison.OrdinalIgnoreCase))command.Environment.Remove(key);
    command.Environment["S9A1_SAVE_PROBE_RUNTIME"]=options.ConnectionString;
    if(dry)command.ArgumentList.Add("-DryRun");
    using var process=Process.Start(command)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
    try{await process.WaitForExitAsync(timeout.Token);}catch{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();throw;}
    string output=await stdout,error=await stderr;
    if(process.ExitCode!=0)Console.WriteLine("EXPECTED/FAIL "+mode+": "+error);
    return(process.ExitCode,output);
}
var dry=await Run("Backup",dry:true);Assert(dry.Code==0&&!Directory.Exists(LocalSaveManagement.BackupRoot(sourceRoot)),"Dry-run does not create dumps or connect to MySQL");
Assert((await Run("Backup",sha:new string('0',64))).Code!=0,"Changed reviewed profile rejected before database use");
var first=await Run("Backup");Assert(first.Code==0,"Consistent stopped source backup succeeds");
var snapshot=LocalSaveManagement.ReadBackups(sourceRoot).Single();
using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalSaveManagement.BackupPath(sourceRoot,snapshot.Id),"manifest.json")));
string hash=manifest.RootElement.GetProperty("Sha256").GetString()!;
Assert(manifest.RootElement.GetProperty("Phase").GetString()=="Active"&&manifest.RootElement.GetProperty("DatabaseId").GetGuid()==databaseId,"Player snapshot retains active logical identity");
var rehearsalDry=await Run("Rehearse",snapshot,true);Assert(rehearsalDry.Code==0&&rehearsalDry.Output.Contains(profile.Rehearsal.Database!),"Dry-run exposes the exact isolated target");
var restored=await Run("Rehearse",snapshot);Assert(restored.Code==0,"Actual independent standalone restore verifies dump equality");
using(var reply=JsonDocument.Parse(restored.Output)){string proof=reply.RootElement.GetProperty("ProofPath").GetString()!;using var evidence=JsonDocument.Parse(File.ReadAllText(proof));var e=evidence.RootElement;Assert(e.GetProperty("RestoredSha256").GetString()==hash&&e.GetProperty("DatabaseId").GetGuid()==databaseId&&e.GetProperty("Phase").GetString()=="Active","Restore proof binds exact bytes, identity and phase");}
Assert((await Run("Rehearse",snapshot)).Code!=0,"Nonempty isolated target is never overwritten on retry");
string payload=Path.Combine(LocalSaveManagement.BackupPath(sourceRoot,snapshot.Id),"backup.sql");
using(var file=new FileStream(payload,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){int original=file.ReadByte();file.Position=0;file.WriteByte((byte)(original^1));}
Assert((await Run("Rehearse",snapshot)).Code!=0,"Tampered payload rejected without importing");
using(var file=new FileStream(payload,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){int changed=file.ReadByte();file.Position=0;file.WriteByte((byte)(changed^1));}
Assert((await Run("Backup")).Code==0,"Source still exports after independent restoration and rejection paths");
Assert(LocalSaveManagement.ReadBackups(sourceRoot).All(b=>{using var m=JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalSaveManagement.BackupPath(sourceRoot,b.Id),"manifest.json")));return m.RootElement.GetProperty("Sha256").GetString()==hash;}),"Source player facts remain byte-identical");
Console.WriteLine($"PASS {checks} real MySQL save checks; source disposable; target retained for inspection; no player database used");
Console.WriteLine("Evidence directory: "+LocalSaveManagement.BackupRoot(sourceRoot));
'@
[IO.File]::WriteAllText((Join-Path $run 'Program.cs'),$code,[Text.UTF8Encoding]::new($false))
& dotnet run --project (Join-Path $run 'Probe.csproj') --configuration Release -p:NuGetAudit=false -- ([IO.Path]::GetFullPath($Root)) ([IO.Path]::GetFullPath($ConfigPath)) ([IO.Path]::GetFullPath($RehearsalProfilePath))
if($LASTEXITCODE -ne 0){throw 'Local save real MySQL probe failed'}
