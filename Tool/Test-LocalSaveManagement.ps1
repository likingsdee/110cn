[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$run=Join-Path $Root ('Work/LocalSaveTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$link=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LocalSaveManagement.cs'))
[IO.File]::WriteAllText((Join-Path $run 'Probe.csproj'),('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><Compile Include="'+$link+'" Link="LocalSaveManagement.cs" /></ItemGroup></Project>'))
$code=@'
using System.Text.Json;
using System.Security.Cryptography;
using S9A1.LauncherUI;
int checks=0;
void Assert(bool value,string message){if(!value)throw new Exception(message);checks++;}
void Reject(Action action,string message){try{action();}catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException){checks++;return;}throw new Exception(message);}
string root=Path.Combine(AppContext.BaseDirectory,"source with spaces");
Directory.CreateDirectory(Path.Combine(root,"Tool"));Directory.CreateDirectory(Path.Combine(root,"Server","config"));
File.WriteAllText(Path.Combine(root,"Tool","Local-Run.ps1"),"fixture");
File.WriteAllText(Path.Combine(root,"Tool","Manage-LocalSaves.ps1"),"fixture");
Assert(LocalSaveManagement.Load(root).Problem!="","Missing maintenance configuration remains explicit");
string bin=Path.Combine(root,"mysql bin"),credential=Path.Combine(root,"private.cnf");Directory.CreateDirectory(bin);
File.WriteAllText(Path.Combine(bin,"mysql.exe"),"fixture");File.WriteAllText(Path.Combine(bin,"mysqldump.exe"),"fixture");File.WriteAllText(credential,"fixture");
string target="s9a1_test_"+Guid.NewGuid().ToString("N");
var profile=new {Format="S9A1-LocalSaveManagement/v1",MySqlBin=bin,BackupCredentialsFile=credential,Rehearsal=new{ServerUuid=Guid.NewGuid(),Port=23690,Database=target,CredentialsFile=credential}};
File.WriteAllText(LocalSaveManagement.ProfilePath(root),JsonSerializer.Serialize(profile));
var ready=LocalSaveManagement.Load(root);Assert(ready.Problem==""&&ready.Target!.Database==target,"Explicit isolated target loaded");
var command=LocalSaveManagement.Command(root,"Backup",ready.ProfileSha256);
Assert(command.UseShellExecute==false&&command.CreateNoWindow,"Hidden captured process");
Assert(command.ArgumentList.Contains(root)&&command.ArgumentList.Contains(ready.ProfileSha256),"Paths and reviewed configuration are distinct argv fields");
Reject(()=>LocalSaveManagement.Command(root,"Erase",ready.ProfileSha256),"Unknown operation rejected");
string id="20261120-120000-"+Guid.NewGuid().ToString("N"),folder=Path.Combine(LocalSaveManagement.BackupRoot(root),id);Directory.CreateDirectory(folder);
byte[] payload="test backup"u8.ToArray();File.WriteAllBytes(Path.Combine(folder,"backup.sql"),payload);
var manifest=new{Format="S9A1-MySqlBackup/v1",RecoveryMode="FullSnapshot",StorageFormatVersion=6,ComparisonProfile="mysqldump-primary-key/v2",Database="source",DatabaseId=Guid.NewGuid(),ServerUuid=Guid.NewGuid(),Port=23689,Phase="Active",Modules="foundation,local-entry",WriterGeneration=3,Payload="backup.sql",Bytes=payload.Length,Sha256=Convert.ToHexString(SHA256.HashData(payload)),FinishedUtc="2026-11-20T04:00:00Z"};
File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(manifest));
var rows=LocalSaveManagement.ReadBackups(root);Assert(rows.Length==1&&rows[0].Id==id,"Only complete snapshot directories listed");
var rehearse=LocalSaveManagement.Command(root,"Rehearse",ready.ProfileSha256,rows[0]);
Assert(rehearse.ArgumentList.Contains(id)&&rehearse.ArgumentList.Contains(rows[0].ManifestSha256),"Rehearsal freezes selected snapshot and digest");
Reject(()=>LocalSaveManagement.BackupPath(root,"../escape"),"Traversal rejected");
File.WriteAllText(Path.Combine(folder,"manifest.json"),"{}");Assert(LocalSaveManagement.ReadBackups(root).Length==0,"Malformed backups are not offered for restoration");
File.WriteAllText(LocalSaveManagement.ProfilePath(root),JsonSerializer.Serialize(new {Format="S9A1-LocalSaveManagement/v1",MySqlBin=bin,BackupCredentialsFile=credential,Rehearsal=new{ServerUuid=Guid.NewGuid(),Port=23690,Database="players",CredentialsFile=credential}}));
Assert(LocalSaveManagement.Load(root).Problem!="","Player schema cannot be a rehearsal target");
Console.WriteLine($"PASS {checks} local save boundary checks; no database or UI launched");
'@
[IO.File]::WriteAllText((Join-Path $run 'Program.cs'),$code,[Text.UTF8Encoding]::new($false))
& dotnet run --project (Join-Path $run 'Probe.csproj') --configuration Release -p:NuGetAudit=false
if($LASTEXITCODE -ne 0){throw 'Local save management probe failed'}
. (Join-Path $Root 'Tool/MySql-BackupNative.ps1')
$dump=Join-Path $run 'canonical.sql'
$trigger='/*!50003 CREATE*/ /*!50017 DEFINER=`source``user`@`localhost`*/ /*!50003 TRIGGER `sample` BEFORE INSERT ON `sample` FOR EACH ROW SET NEW.value=1 */;;'
$data='INSERT INTO `sample` VALUES (''/*!50017 DEFINER=`player`@`text`*/'');'
[IO.File]::WriteAllText($dump,$trigger+"`r`n"+$data+"`r`n",[Text.UTF8Encoding]::new($false))
Convert-MySqlPortableDump $dump
$expected='/*!50003 CREATE*/ /*!50003 TRIGGER `sample` BEFORE INSERT ON `sample` FOR EACH ROW SET NEW.value=1 */;;'+"`n"+$data+"`n"
if([IO.File]::ReadAllText($dump) -cne $expected){throw 'Portable dump changed data or trigger body.'}
$hash=(Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash
Convert-MySqlPortableDump $dump
if((Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash -cne $hash){throw 'Portable dump is not idempotent.'}
[IO.File]::WriteAllText($dump,'/*!50003 CREATE*/ /*!50017 DEFINER=unsupported */ /*!50003 TRIGGER `sample`', [Text.UTF8Encoding]::new($false))
$before=(Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash
$rejected=$false
try{Convert-MySqlPortableDump $dump}catch{$rejected=$true}
if(!$rejected -or (Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash -cne $before -or @(Get-ChildItem -LiteralPath $run -Filter '*.portable-*').Count -ne 0){throw 'Unknown trigger syntax must fail without replacing its source or leaving private stages.'}
Write-Output 'PASS portable dump data/body preservation, LF, idempotence and unsupported-syntax rollback'
