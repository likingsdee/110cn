[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root)
$shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
. (Join-Path $Root 'Tool/Launcher-UI.ps1')
$run=Join-Path $Root ('Work/LauncherUIStartupTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$checks=0
function Assert($Condition,[string]$Message){if(!$Condition){throw $Message};$script:checks++}
function Fail([scriptblock]$Body){$failed=$false;try{& $Body|Out-Null}catch{$failed=$true};Assert $failed 'Expected rejection'}
foreach($relative in @('Tool/Launcher-UI.ps1','Tool/Local-Run.ps1','Tool/Test-LauncherUIStartup.ps1')) {
    $path=Join-Path $Root $relative;$tokens=$null;$errors=$null
    [void][Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    Assert ($errors.Count -eq 0) ('ParseFile: '+$relative)
    $bytes=[IO.File]::ReadAllBytes($path)
    Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) ('BOM: '+$relative)
}
# Execute the production routing block in isolated child shells. Substitute
# effects; never run Local-Run against the live project or open a GUI.
$text=[IO.File]::ReadAllText((Join-Path $Root 'Tool/Local-Run.ps1'))
$from=$text.IndexOf('    # Interactive daily entries');$to=$text.IndexOf('    # The matching game launcher',$from)
Assert ($from -gt 0 -and $to -gt $from) 'Daily routing block missing'
$prefix=@'
param([string]$Mode,[switch]$ServerOnly,[switch]$NonInteractive,[switch]$PreferExistingServer,[switch]$ReadyServer,[string]$Output)
$Root='E:/synthetic repository';$ClientDirectory='E:/synthetic client';$NoCapture=$true;$ReadyTimeoutSeconds=600;$StoppedDataBackup=''
function Record($Text){[IO.File]::AppendAllText($Output,$Text+[Environment]::NewLine)}
function Stop-LauncherUI {Record 'stop-ui'}
function Stop-Local {Record 'stop-game'}
function Get-ReusableReadyServer {if($ReadyServer){return @{Server='ready'}}}
$preparationTimer=[Diagnostics.Stopwatch]::StartNew()
function Set-LocalRunProgress {}
function Start-LauncherUI {Record 'open-ui'}
'@
$fixture=Join-Path $run 'route.ps1'
[IO.File]::WriteAllText($fixture,($prefix+[Environment]::NewLine+$text.Substring($from,$to-$from)+[Environment]::NewLine+"Record 'direct'"),[Text.UTF8Encoding]::new($true))
$cases=@(
    @{Mode='Start';Flags=@();Expected='stop-ui,stop-game,open-ui'},
    @{Mode='BuildRun';Flags=@();Expected='stop-ui,stop-game,open-ui'},
    @{Mode='Start';Flags=@('-NonInteractive');Expected='stop-game,direct'},
    @{Mode='BuildRun';Flags=@('-ServerOnly');Expected='stop-game,direct'},
    @{Mode='Start';Flags=@('-NonInteractive','-PreferExistingServer','-ReadyServer');Expected='direct'},
    @{Mode='Start';Flags=@('-NonInteractive','-PreferExistingServer');Expected='stop-game,direct'},
    @{Mode='Stop';Flags=@();Expected='stop-ui,stop-game'},
    @{Mode='Stop';Flags=@('-ServerOnly');Expected='stop-game'})
foreach($case in $cases) {
    $output=Join-Path $run ([guid]::NewGuid().ToString('N')+'.txt')
    & $shell -NoProfile -File $fixture -Mode $case.Mode -Output $output @($case.Flags)
    Assert ($LASTEXITCODE -eq 0) 'Routing shell failed'
    Assert (([IO.File]::ReadAllLines($output) -join ',') -ceq $case.Expected) ('Unexpected route: '+$case.Mode+' '+$case.Flags)
}
# Exercise the real progress writer without running lifecycle effects.
$ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$null,[ref]$null)
$writer=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Set-LocalRunProgress'},$true)
. ([scriptblock]::Create($writer.Extent.Text))
$progressReady=$true;$ProgressFile=Join-Path $run 'progress.json'
$preparationTimer=[Diagnostics.Stopwatch]::StartNew()
Set-LocalRunProgress 45 '编译服务端' '依赖下载中'
$snapshot=Read-LauncherUIJson $ProgressFile
Assert ($snapshot.Percent -eq 45 -and $snapshot.State -eq 'Running' -and $snapshot.Detail -eq '依赖下载中') 'Progress stage not persisted'
Set-LocalRunProgress $progressPercent $progressStage '模拟失败' 'Failed'
$snapshot=Read-LauncherUIJson $ProgressFile
Assert ($snapshot.Percent -eq 45 -and $snapshot.State -eq 'Failed' -and $snapshot.Detail -eq '模拟失败') 'Failure lost last stage'
Set-LocalRunProgress 70 '准备启动' ''
Assert ($buildSeconds -ge 0) 'Build elapsed time missing'
Assert ($preparationSeconds -ge 0 -and (Read-LauncherUIJson $ProgressFile).PreparationSeconds -ge 0) 'Preparation timing missing'
Set-LocalRunProgress 80 '创建进程' ''
Set-LocalRunProgress 85 '等待初始化' ''
Set-LocalRunProgress 85 '等待初始化' '模拟启动失败' 'Failed'
Assert ($startupSeconds -ge 0 -and (Read-LauncherUIJson $ProgressFile).State -eq 'Failed') 'Failed startup timing missing'
Set-LocalRunProgress 100 '已就绪' '' 'Complete'
Assert ((Read-LauncherUIJson $ProgressFile).Percent -eq 100) 'Completion missing'
$progressReady=$false
# Real cache hashing and atomic pointer; synthetic publisher permits controlled
# failure/corruption tests without launching any UI or game.
$synthetic=Join-Path $run '源码 空格';$source=Join-Path $synthetic 'ClientTools/LauncherUI'
[void][IO.Directory]::CreateDirectory($source)
[IO.File]::WriteAllText((Join-Path $source 'Program.cs'),'v1')
$script:builds=0;$script:failPublish=$false;$script:mutate=$false
function Publish-LauncherUI([string]$Root,[string]$Directory,[string]$Artifacts) {
    $script:builds++
    if($script:failPublish){throw 'Synthetic publish failure'}
    foreach($name in @('S9A1LauncherUI.exe','S9A1LauncherUI.dll','S9A1LauncherUI.deps.json','S9A1LauncherUI.runtimeconfig.json','wwwroot/index.html','Updater.ps1')) {
        $file=Join-Path $Directory $name;[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file));[IO.File]::WriteAllText($file,'synthetic '+$script:builds)
    }
    if($script:mutate){[IO.File]::WriteAllText((Join-Path $Root 'ClientTools/LauncherUI/Program.cs'),'changed during publish')}
}
$first=Get-LauncherUIPackage $synthetic
Assert ([IO.File]::Exists($first) -and $script:builds -eq 1) 'Missing UI must build'
Assert ((Get-LauncherUIPackage $synthetic) -ceq $first -and $script:builds -eq 1) 'Matching UI must reuse'
[IO.File]::WriteAllText($first,'corrupt')
$second=Get-LauncherUIPackage $synthetic
Assert ($second -cne $first -and $script:builds -eq 2) 'Corrupt output must rebuild separately'
$third=Get-LauncherUIPackage $synthetic -Force
Assert ($third -cne $second -and $script:builds -eq 3) 'BuildRun must force UI build'
$pointer=Join-Path $synthetic 'Work/LauncherUI/current.json';$before=[IO.File]::ReadAllText($pointer)
$script:failPublish=$true;Fail {Get-LauncherUIPackage $synthetic -Force};$script:failPublish=$false
Assert ([IO.File]::ReadAllText($pointer) -ceq $before) 'Failed build replaced working pointer'
$script:mutate=$true;Fail {Get-LauncherUIPackage $synthetic -Force};$script:mutate=$false
Assert ([IO.File]::ReadAllText($pointer) -ceq $before) 'Changed source published mixed output'
$fourth=Get-LauncherUIPackage $synthetic
Assert ($fourth -cne $third) 'Changed UI source must rebuild'
$manifest=Read-LauncherUIJson $pointer;$manifest.Files[0].Path='../../foreign.exe'
Assert (!(Test-LauncherUIPackage ([IO.Path]::GetDirectoryName($fourth)) $manifest)) 'Manifest path escaped output'
$arguments=Get-LauncherUIArguments 'E:/root space' 'BuildRun' 'E:/client & 中文' $true 450 'E:/backup space'
Assert (($arguments -join '|') -ceq '--root|E:/root space|--source-mode|BuildRun|--ready-timeout-seconds|450|--client-directory|E:/client & 中文|--no-capture|--stopped-data-backup|E:/backup space') 'UI handoff dropped arguments'
# Verify production identity matching with synthetic observations only.
$ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$null,[ref]$null)
foreach($name in @('Same-Path','Match-Identity')) {
    $function=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true)
    Invoke-Expression $function.Extent.Text
}
$script:live=$null;$script:stops=0
function Process-Identity([int]$ProcessId){return $script:live}
function Stop-Verified($Identity){$script:stops++}
$receiptPath=Join-Path $synthetic 'Work/LauncherUI/process.json'
$identity=[pscustomobject]@{ProcessId=123;StartedUtcTicks=100;ExecutablePath=$fourth;CommandLine='synthetic command'}
function Save-Receipt {Write-LauncherUIJson $receiptPath @{Root=$synthetic;Process=$identity}}
$script:live=$identity;Save-Receipt;Stop-LauncherUI $synthetic
Assert ($script:stops -eq 1 -and ![IO.File]::Exists($receiptPath)) 'Owned UI was not stopped'
$script:live=[pscustomobject]@{ProcessId=123;StartedUtcTicks=200;ExecutablePath=$fourth;CommandLine='synthetic command'}
Save-Receipt;Stop-LauncherUI $synthetic
Assert ($script:stops -eq 1) 'Reused PID was stopped'
$script:live=[pscustomobject]@{ProcessId=123;StartedUtcTicks=100;ExecutablePath='E:\foreign\S9A1LauncherUI.exe';CommandLine='synthetic command'}
Save-Receipt;Stop-LauncherUI $synthetic
Assert ($script:stops -eq 1) 'Foreign image was stopped'
$script:live=[pscustomobject]@{ProcessId=123;StartedUtcTicks=100;ExecutablePath=$fourth;CommandLine='changed command'}
Save-Receipt;Fail {Stop-LauncherUI $synthetic}
Assert ($script:stops -eq 1 -and [IO.File]::Exists($receiptPath)) 'Changed command was stopped or receipt lost'
Write-LauncherUIJson $receiptPath @{Root='E:\foreign';Process=$identity}
Fail {Stop-LauncherUI $synthetic}
Assert ($script:stops -eq 1) 'Foreign repository was stopped'
# Compile only the production command builder in a console probe. Neither
# WinForms nor WebView2 is instantiated; ProcessStartInfo is inspected, not run.
$probe=Join-Path $run 'probe';[void][IO.Directory]::CreateDirectory($probe)
$linked=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LauncherStartup.cs'))
$context=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LauncherClientContext.cs'))
$progressModel=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LauncherRunProgress.cs'))
$reportModel=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/OriginUpdateReport.cs'))
$diagnostics=[Security.SecurityElement]::Escape((Join-Path $Root 'ClientTools/LauncherUI/LauncherDiagnostics.cs'))
[IO.File]::WriteAllText((Join-Path $probe 'Probe.csproj'),('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><Compile Include="'+$linked+'" Link="LauncherStartup.cs" /><Compile Include="'+$context+'" Link="LauncherClientContext.cs" /><Compile Include="'+$progressModel+'" Link="LauncherRunProgress.cs" /><Compile Include="'+$reportModel+'" Link="OriginUpdateReport.cs" /></ItemGroup></Project>'))
$code=@'
using S9A1.LauncherUI;
using System.Diagnostics;
if(args.Length==2 && args[0]=="--background") {File.WriteAllText(args[1],Environment.ProcessId.ToString());Thread.Sleep(45000);return;}
var root=Path.Combine(AppContext.BaseDirectory,"source 中文 space");Directory.CreateDirectory(Path.Combine(root,"Tool"));
File.WriteAllText(Path.Combine(root,"Tool","Local-Run.ps1"),"synthetic");
void Assert(bool value){if(!value)throw new Exception("Command handoff assertion failed");}
string Value(ProcessStartInfo p,string flag)=>p.ArgumentList[p.ArgumentList.IndexOf(flag)+1];
var options=LauncherStartup.Parse(["--source-mode","BuildRun","--client-directory","E:/client & 中文","--no-capture","--ready-timeout-seconds","450","--stopped-data-backup","E:/backup"]);
var progress = new LauncherRunProgress();
var progressPath = progress.Begin(root);
Assert(progress.Active && progress.Report!.Percent == 0);
void Progress(int percent, string state, string detail="") => File.WriteAllText(progressPath,
    System.Text.Json.JsonSerializer.Serialize(new RunProgressReport(1,percent,"测试阶段",detail,state)));
Progress(45,"Running"); progress.Poll(); Assert(progress.Report!.Percent == 45);
File.WriteAllText(progressPath,"partial {"); progress.Poll(); Assert(progress.Report!.Percent == 45);
Progress(100,"Complete"); progress.Poll(); Assert(progress.Report!.Percent == 99);
progress.Finish(false,"未收到就绪状态"); Assert(!progress.Active && progress.Report!.State=="Failed" && progress.Report.Percent<100);
Assert(progress.Begin(root)==progressPath && !File.Exists(progressPath));
Progress(85,"Failed","资源初始化失败"); progress.Finish(true,"脚本退出");
Assert(progress.Report!.State=="Failed" && progress.Report.Detail=="资源初始化失败");
progress.Begin(root); Progress(20,"Cancelled","用户取消"); progress.Finish(true,"结束"); Assert(progress.Report!.State=="Cancelled");
progress.Begin(root); Progress(100,"Complete"); progress.Finish(true,"服务端就绪"); Assert(progress.Report!.Percent==100 && progress.Report.State=="Complete");
progress.Begin(root); File.WriteAllText(progressPath,System.Text.Json.JsonSerializer.Serialize(new RunProgressReport(1,95,"已就绪","","Running",46.4,5.8,true))); progress.Finish(true,"完成"); Assert(progress.Report!.BuildReused && progress.Report.StartupSeconds==5.8 && progress.Report.BuildSeconds==46.4);
progress.Begin(root); File.WriteAllText(progressPath,System.Text.Json.JsonSerializer.Serialize(new RunProgressReport(1,100,"复用","","Complete",null,0,true,true))); progress.Finish(true,"完成"); Assert(progress.Report!.ServerReused && progress.Report.StartupSeconds==0);
progress.Clear(); Assert(progress.View is null); progress.Cleanup(); Assert(!File.Exists(progressPath));
var p=options.CreateCommand(root,options.ClientDirectory!,progressFile:progressPath);
Assert(Value(p,"-ProgressFile")==progressPath && p.ArgumentList.Contains("-PreferExistingServer"));
Assert(Value(p,"-File")==Path.Combine(root,"Tool","Local-Run.ps1"));
Assert(Value(p,"-Mode")=="BuildRun" && p.ArgumentList.Contains("-NonInteractive") && p.ArgumentList.Contains("-NoCapture"));
Assert(Value(p,"-ClientDirectory")=="E:/client & 中文" && Value(p,"-Root")==root && Value(p,"-ReadyTimeoutSeconds")=="450" && Value(p,"-StoppedDataBackup")=="E:/backup");
Assert(p.WindowStyle==ProcessWindowStyle.Hidden && Path.IsPathFullyQualified(p.FileName));
Assert(Value(LauncherStartup.Parse([]).CreateCommand(root,"client"),"-Mode")=="Start");
var sync=LauncherStartup.Parse([]).CreateCommand(root,"client",syncOrigin:true);
var planned=LauncherStartup.Parse([]).CreateCommand(root,"client",syncOrigin:true,originPlan:"E:/review 中文/sync.json");
Assert(Value(planned,"-OriginPlan")=="E:/review 中文/sync.json");
var report=System.Text.Json.JsonSerializer.Deserialize<OriginUpdateReport>("""{"State":"Ready","Checked":true,"Before":"abc","Target":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","Current":{"Hash":"abc"},"Incoming":[{"Subject":"中文","Message":"full message"}]}""",new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive=true })!;
Assert(report.CanSync && report.Incoming[0].Subject=="中文");
report.State="Failed";report.Error="Git fetch 失败：secret remote url";
Assert(!report.CanSync && report.ErrorSummary.Contains("代理") && !report.ErrorSummary.Contains("secret"));
report.State="Ready";report.Current!.Hash="changed";Assert(!report.CanSync);

Assert(!sync.ArgumentList.Contains("-PreferExistingServer"));
Assert(Value(sync,"-Mode")=="BuildRun" && sync.ArgumentList.Contains("-SyncOrigin") && sync.ArgumentList.Contains("-NonInteractive"));
Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory",null);
Assert(LauncherClientContext.ServerRoot(root)==Path.Combine(root,"Server"));
Assert(LauncherClientContext.Resolve(root,"","saved")=="saved");
var config=Path.Combine(root,"Server","config");Directory.CreateDirectory(config);
File.WriteAllText(Path.Combine(config,"server.json"),"""{"Gameplay":{"ClientDirectory":"server default"}}""");
Assert(LauncherClientContext.Resolve(root,"","saved")=="server default");
File.WriteAllText(Path.Combine(config,"local.json"),"""{"Gameplay":{"ClientDirectory":"selected 中文 client"}}""");
Assert(LauncherClientContext.Resolve(root,"","saved")=="selected 中文 client");
Assert(LauncherClientContext.Resolve(root,"explicit","saved")=="explicit");
Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory","environment");
Assert(LauncherClientContext.Resolve(root,"","saved")=="environment");
Environment.SetEnvironmentVariable("SERVE100_NEXT_Gameplay__ClientDirectory",null);
File.Delete(Path.Combine(root,"Tool","Local-Run.ps1"));File.WriteAllText(Path.Combine(root,"Start-Game.ps1"),"synthetic");
Assert(LauncherClientContext.ServerRoot(root)==root);
bool rejected=false;try{options.CreateCommand(root,"client",syncOrigin:true);}catch(InvalidOperationException){rejected=true;}Assert(rejected);
var release=options.CreateCommand(root,"client");Assert(Value(release,"-File")==Path.Combine(root,"Start-Game.ps1"));
Assert(Value(options.CreateCommand(root,"client",progressFile:progressPath),"-ProgressFile")==progressPath);
Assert(!release.ArgumentList.Contains("-Mode") && !release.ArgumentList.Contains("-NoCapture") && !release.ArgumentList.Contains("-StoppedDataBackup"));
var releaseConfig=Path.Combine(root,"config");Directory.CreateDirectory(releaseConfig);
File.WriteAllText(Path.Combine(releaseConfig,"client.local.json"),"""{"ClientDirectory":"release selected client"}""");
Assert(LauncherClientContext.Resolve(root,"","old saved client")=="release selected client");
Assert(LauncherClientContext.ValidationError(null) is not null);
Assert(LauncherClientContext.ValidationError(root)!.Contains("DNF.exe"));
var client=Path.Combine(root,"客户端 & ' $ test");Directory.CreateDirectory(client);
foreach(var file in new[]{"DNF.exe","DNFBase.dll","TenProxy.dll","Script.pvf","sk.dat","dstr.dat","D3DX9_43.dll","fmodex64.dll"}) File.WriteAllText(Path.Combine(client,file),"fixture");
foreach(var folder in new[]{"ImagePacks2","Music","SoundPacks"}) Directory.CreateDirectory(Path.Combine(client,folder));
Assert(LauncherClientContext.ValidationError(client) is null);
File.WriteAllText(Path.Combine(client,"DNF.exe"),"");Assert(LauncherClientContext.ValidationError(client)!.Contains("DNF.exe"));
Assert(LauncherClientContext.ValidationError(Path.Combine(client,"ImagePacks2")) is not null);
// Run only synthetic scripts through the actual Windows PowerShell 5.1 capture
// wrapper. No elevation, WinForms, client, server or player data is involved.
foreach(var fixture in new[]{("Write-Output '标准输出中文'; [Console]::Error.WriteLine('标准错误中文'); exit 7",7), ("throw '异常详情中文'",1), ("if (",1)})
{
    var script=Path.Combine(client,"fixture.ps1");var log=Path.Combine(client,"诊断日志.log");
    File.WriteAllText(script,fixture.Item1,new System.Text.UTF8Encoding(true));File.WriteAllText(log,"header\n",new System.Text.UTF8Encoding(true));
    var command=new ProcessStartInfo(release.FileName){UseShellExecute=false,WorkingDirectory=client,CreateNoWindow=true};
    foreach(var argument in new[]{"-NoProfile","-ExecutionPolicy","Bypass","-File",script})command.ArgumentList.Add(argument);
    using var child=Process.Start(LauncherDiagnostics.Capture(command,log))!;
    if(!child.WaitForExit(30000)){child.Kill(true);child.WaitForExit();throw new Exception("Synthetic log capture timed out");}
    var receipt=File.ReadAllText(log);
    var captured=File.ReadAllText(log+".stdout.log")+File.ReadAllText(log+".stderr.log");
    Assert(child.ExitCode==fixture.Item2 && receipt.Contains("启动脚本退出码："+fixture.Item2));
    Assert(fixture.Item2==7 ? captured.Contains("标准输出中文")&&captured.Contains("标准错误中文") : captured.Contains(fixture.Item1.StartsWith("throw")?"异常详情中文":"ParserError"));
}
// A living descendant inherits output handles. The UI must finish when the
// script exits, without waiting for that descendant to close its output.
string Ps(string value)=>"'"+value.Replace("'","''")+"'";
var marker=Path.Combine(client,"background.pid");var detach=Path.Combine(client,"detach.ps1");var detachedLog=Path.Combine(client,"detached.log");
File.WriteAllText(detach,"param([string]$Marker,[switch]$Verify)\nif(!$Verify){throw 'switch lost'}; $p=[Diagnostics.ProcessStartInfo]::new("+Ps(Environment.ProcessPath!)+",('--background '+[char]34+$Marker+[char]34));$p.UseShellExecute=$false;$p.CreateNoWindow=$true;[void][Diagnostics.Process]::Start($p);Write-Output 'parent complete'",new System.Text.UTF8Encoding(true));
var detachedStart=new ProcessStartInfo(release.FileName){UseShellExecute=false,WorkingDirectory=client};
foreach(var argument in new[]{"-NoProfile","-File",detach,"-Marker",marker,"-Verify"})detachedStart.ArgumentList.Add(argument);
using(var wrapper=Process.Start(LauncherDiagnostics.Capture(detachedStart,detachedLog))!)
{
    try
    {
        Assert(wrapper.WaitForExit(20000));Assert(wrapper.ExitCode==0);
        for(int wait=0;wait<100&&!File.Exists(marker);wait++)Thread.Sleep(50);
        using var background=Process.GetProcessById(int.Parse(File.ReadAllText(marker)));
        Assert(!background.HasExited && File.ReadAllText(detachedLog).Contains("启动脚本退出码：0"));
    }
    finally
    {
        if(!wrapper.HasExited){wrapper.Kill(true);wrapper.WaitForExit();}
        if(File.Exists(marker)){using var background=Process.GetProcessById(int.Parse(File.ReadAllText(marker)));if(!background.HasExited && background.MainModule!.FileName==Environment.ProcessPath){background.Kill();background.WaitForExit();}}
    }
}
foreach(var bad in new[]{new[]{"--source-mode","Stop"},new[]{"--ready-timeout-seconds","0"},new[]{"--client-directory"}}){bool failed=false;try{LauncherStartup.Parse(bad);}catch(ArgumentException){failed=true;}Assert(failed);}
Console.WriteLine("PASS production UI source/Release handoff, Git sync mode, configured GM paths, bounds and nonrecursive startup");
'@
[IO.File]::WriteAllText((Join-Path $probe 'Program.cs'),$code,[Text.UTF8Encoding]::new($false))
$projectPath=Join-Path $probe 'Probe.csproj'
[IO.File]::WriteAllText($projectPath,([IO.File]::ReadAllText($projectPath).Replace('</ItemGroup>','<Compile Include="'+$diagnostics+'" Link="LauncherDiagnostics.cs" /></ItemGroup>')))
& dotnet run --project (Join-Path $probe 'Probe.csproj') --configuration Release
Assert ($LASTEXITCODE -eq 0) 'Command probe failed'
Write-Output "PASS Windows PowerShell $($PSVersionTable.PSVersion): $checks startup, cache, failure and handoff checks. No UI or game started."
