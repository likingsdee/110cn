[CmdletBinding()]
param([string]$Root = '')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$testRoot=Join-Path $Root ('Work/ReleaseStartupTests/'+[guid]::NewGuid().ToString('N')+'/发布 测试')
[IO.Directory]::CreateDirectory($testRoot)|Out-Null
. (Join-Path $Root 'Tool/Release/Start-Game.ps1') -Root $Root -Library
function Assert($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Read-ActiveLog([string]$Path) {
    $stream=[IO.FileStream]::new($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    $reader=[IO.StreamReader]::new($stream)
    try {return $reader.ReadToEnd()} finally {$reader.Dispose()}
}
function Must-Fail([scriptblock]$Action,[string]$Message){$failed=$false;try{& $Action}catch{$failed=$true};Assert $failed $Message}
$testServer=$null
try {
    foreach($relative in @('Tool/Release/Start-Game.ps1','Tool/Publish-Original.ps1','Tool/Publish-QuickTest.ps1','ClientTools/QuickTest-Plugin.ps1')){
        $file=Join-Path $Root $relative
        $tokens=$null;$errors=$null
        [void][Management.Automation.Language.Parser]::ParseFile($file,[ref]$tokens,[ref]$errors)
        Assert ($errors.Count -eq 0) ('Windows PowerShell parser: '+$relative)
        $bytes=[IO.File]::ReadAllBytes($file)
        Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) ('Missing UTF-8 BOM: '+$relative)
    }
    $client=Join-Path $testRoot '客户端'
    [IO.Directory]::CreateDirectory($client)|Out-Null
    foreach($name in @('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')){[IO.File]::WriteAllText((Join-Path $client $name),'fixture')}
    foreach($name in @('ImagePacks2','Music','SoundPacks')){[IO.Directory]::CreateDirectory((Join-Path $client $name))|Out-Null}
    $config=Join-Path $testRoot 'config/client.local.json'
    Must-Fail {Resolve-ReleaseClient $config '' $false $true} 'First noninteractive launch must require a path'
    $script:pickerCalls=0
    function Select-ReleaseClient {$script:pickerCalls++;return $client}
    Assert ((Resolve-ReleaseClient $config '' $false $false) -eq $client) 'First launch must choose client'
    Assert ($script:pickerCalls -eq 1) 'Picker not used on first launch'
    Save-ReleaseJson $config @{Schema=1;ClientDirectory=$client}
    Assert ((Resolve-ReleaseClient $config '' $false $false) -eq $client) 'Saved client must be reused'
    Assert ($script:pickerCalls -eq 1) 'Saved client unexpectedly opened picker'
    [void](Resolve-ReleaseClient $config '' $true $false)
    Assert ($script:pickerCalls -eq 2) 'Explicit reselection did not use picker'
    Save-ReleaseJson $config @{Schema=1;ClientDirectory=(Join-Path $testRoot 'missing')}
    [void](Resolve-ReleaseClient $config '' $false $false)
    Assert ($script:pickerCalls -eq 3) 'Invalid saved directory did not use picker'
    $before=[IO.File]::ReadAllText($config)
    function Select-ReleaseClient {throw 'Synthetic cancel'}
    Must-Fail {Resolve-ReleaseClient $config '' $false $false} 'Cancel must fail'
    Assert ([IO.File]::ReadAllText($config) -eq $before) 'Cancel changed saved configuration'
    Must-Fail {Resolve-ReleaseClient $config (Join-Path $testRoot 'missing') $false $true} 'Incomplete client accepted'
    $portFixture=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $portFixture.Start()
    $occupiedPort=$portFixture.LocalEndpoint.Port
    try {
        Must-Fail {Assert-ReleasePortsAvailable @($occupiedPort)} 'Occupied port accepted'
        Assert ($portFixture.Server.IsBound) 'Port check stopped the foreign listener'
    } finally {$portFixture.Stop()}
    Assert-ReleasePortsAvailable @($occupiedPort)
    # An IPv6-only wildcard and the server's IPv4 loopback can share a port.
    # This real listener must not enter the process-shutdown candidate list.
    $ipv6Fixture=[Net.Sockets.TcpListener]::new([Net.IPAddress]::IPv6Any,0)
    $ipv6Fixture.Server.DualMode=$false
    $ipv6Fixture.Start()
    try {
        $ipv6Port=$ipv6Fixture.LocalEndpoint.Port
        Assert (@(Get-ReleasePortOwners @($ipv6Port)).Count -eq 0) 'IPv6 wildcard was treated as an IPv4 process owner'
        Assert-ReleasePortsAvailable @($ipv6Port)
        Assert ($ipv6Fixture.Server.IsBound) 'IPv6 conflict check stopped the foreign listener'
    } finally {$ipv6Fixture.Stop()}
    # Orchestration fixtures do not bind production ports or depend on running user servers.
    $fixtureEntry=[IO.File]::ReadAllText((Join-Path $Root 'Tool/Release/Start-Game.ps1')).Replace('[int[]]$Ports = @(7001,10019)','[int[]]$Ports = @(0)')
    $fixtureEntry=$fixtureEntry.Replace('        Stop-ReleaseBlockingServers','        # Foreign production servers are not part of this orchestration fixture.')
    $injectedRead=@'
function Read-ReleaseJson([string]$Path) {
    $faultPath=Join-Path $Root 'session-read-fault'
    if (!$WatchRunId -and $Path.EndsWith('game-session.json') -and [IO.File]::Exists($faultPath)) {
        if ([IO.File]::ReadAllText($faultPath) -eq '2') {
            [IO.File]::WriteAllText($faultPath,'1')
            throw [IO.IOException]::new('Synthetic sharing overlap')
        }
        [IO.File]::Delete($faultPath)
        return ('{' | ConvertFrom-Json)
    }
'@
    $fixtureEntry=$fixtureEntry.Replace('function Read-ReleaseJson([string]$Path) {',$injectedRead)
    # Synthetic helpers must retain the test owner's privilege level for identity checks.
    $fixtureEntry=$fixtureEntry.Replace("if (!`$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { `$start.Verb = 'RunAs' }",'# Fixture helpers stay at the test owner privilege level.')
    [IO.File]::WriteAllText((Join-Path $testRoot 'Start-Game.ps1'),$fixtureEntry,[Text.UTF8Encoding]::new($true))
    [IO.Directory]::CreateDirectory((Join-Path $testRoot 'ClientTools/Launcher'))|Out-Null
    [IO.Directory]::CreateDirectory((Join-Path $testRoot 'ClientTools/ResourceCompatibility'))|Out-Null
    [IO.File]::WriteAllText((Join-Path $testRoot 'ClientTools/Launcher/DNF100Launcher.exe'),'fixture')
    [IO.File]::WriteAllText((Join-Path $testRoot 'Serve100.Host.dll'),'fixture')
    [IO.File]::WriteAllText((Join-Path $testRoot 'config/local.example.json'),'{}')
    $fixture=@'
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
public static class ReleaseFixture {
    public static int Main(string[] args) {
        string root=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        if (Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName)=="QuickTestLoader.exe") return 0;
        if (Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName)=="DNF100ResourceLauncher.exe") {
            root=Path.GetFullPath(Path.Combine(root,"../.."));
            if(File.Exists(Path.Combine(root,"fail-check")))return 7;
            if(!args.Contains("--check-only")) {
                if(!File.Exists(Path.Combine(root,"runtime/next-ready.json")))return 8;
                var instance=new JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(root,"runtime/client-launch/runtime/config/instance.json"))) as System.Collections.Generic.Dictionary<string,object>;
                var client=instance["client"] as System.Collections.Generic.Dictionary<string,object>;
                object native;
                if(!client.TryGetValue("nativePartyNotices",out native)||!(native is bool)||!(bool)native)return 10;
                File.AppendAllText(Path.Combine(root,"client-launched"),"launched\n");
                string clientRoot=(string)client["directory"];
                var start=new ProcessStartInfo(Path.Combine(clientRoot,"DNF.exe"),"--root \""+Path.Combine(root,"client-process")+"\"");
                start.UseShellExecute=false;start.CreateNoWindow=true;
                using(var game=Process.Start(start)) {
                    string logs=Path.Combine(root,"runtime/client-launch/runtime/logs");Directory.CreateDirectory(logs);
                    File.WriteAllText(Path.Combine(logs,"texture-path-latest.log"),
                        "fixture OWNED_CHILD pid="+game.Id+" parent=0 createdFileTime="+game.StartTime.ToUniversalTime().ToFileTimeUtc()+" image="+Path.Combine(clientRoot,"DNF.exe")+" client=True\n"+
                        "fixture MUSIC_ABSOLUTE_PATH_READY pid="+game.Id+" ready\nfixture NPK_ABSOLUTE_PATH_READY pid="+game.Id+" ready\nfixture RESOURCE_STARTUP_READY clients=1 ready\n");
                }
            }
            return 0;
        }
        for(int i=0;i<args.Length-1;i++)if(args[i]=="--root")root=args[i+1];
        string runtime=Path.Combine(root,"runtime");Directory.CreateDirectory(runtime);
        string stop=Path.Combine(runtime,"stop.request");
        if(args.Contains("--request-stop")){File.WriteAllText(stop,"stop");return 0;}
        if(File.Exists(stop))File.Delete(stop);
        if(Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName)=="DNF.exe") {
            DateTime end=DateTime.UtcNow.AddSeconds(90);
            while(!File.Exists(stop)&&DateTime.UtcNow<end)Thread.Sleep(50);
            return 0;
        }
        if(File.Exists(Path.Combine(root,"fail-server"))){Console.Error.WriteLine("SYNTHETIC_RELEASE_STARTUP_FAILURE");return 9;}
        string run="";for(int i=0;i<args.Length-1;i++)if(args[i]=="--run-id")run=args[i+1];
        using(var p=Process.GetCurrentProcess())using(var sha=SHA256.Create()) {
            string host=Path.Combine(root,"Serve100.Host.dll");
            var row=new {RunId=run,ProcessId=p.Id,StartedUtcTicks=p.StartTime.ToUniversalTime().Ticks,HostPath=host,
                HostSha256=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(host))).Replace("-",""),LocalEntry=true,LocalGmCommands=!File.Exists(Path.Combine(root,"gm-off")),NativePartyNotices=true,ChannelPort=7001,GamePort=10019};
            File.WriteAllText(Path.Combine(runtime,"next-ready.json"),new JavaScriptSerializer().Serialize(row));
        }
        DateTime deadline=DateTime.UtcNow.AddSeconds(90);bool logged=false;
        while(!File.Exists(stop)&&DateTime.UtcNow<deadline) {
            if(!logged&&File.Exists(Path.Combine(root,"emit-log"))){Console.Out.WriteLine("HOST_LOG_AFTER_LAUNCHER_EXIT");Console.Out.Flush();logged=true;}
            Thread.Sleep(50);
        }
        return 0;
    }
}
'@
    Add-Type -TypeDefinition $fixture -ReferencedAssemblies @('System.Core','System.Web.Extensions') -OutputAssembly (Join-Path $testRoot 'Serve100.Host.exe') -OutputType ConsoleApplication
    Copy-Item -LiteralPath (Join-Path $testRoot 'Serve100.Host.exe') -Destination (Join-Path $client 'DNF.exe') -Force
    Copy-Item -LiteralPath (Join-Path $testRoot 'Serve100.Host.exe') -Destination (Join-Path $testRoot 'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe')
    $pluginRoot=Join-Path $testRoot 'Plugins/QuickTest100'
    $pluginRelease=Join-Path $pluginRoot 'releases/test'
    [IO.Directory]::CreateDirectory($pluginRelease)|Out-Null
    $pluginNames=@('DNF100QuickTest.dll','QuickTestLoader.exe','QuickTestLoader.dll','QuickTestLoader.deps.json','QuickTestLoader.runtimeconfig.json')
    foreach($name in $pluginNames){[IO.File]::WriteAllText((Join-Path $pluginRelease $name),'fixture')}
    Copy-Item -LiteralPath (Join-Path $testRoot 'Serve100.Host.exe') -Destination (Join-Path $pluginRelease 'QuickTestLoader.exe') -Force
    $pluginManifest=@{Schema=1;Files=@($pluginNames|ForEach-Object{@{Name=$_;SHA256=(Get-FileHash -LiteralPath (Join-Path $pluginRelease $_)).Hash}})}
    Save-ReleaseJson (Join-Path $pluginRoot 'current.json') @{Schema=1;Release='test'}
    Save-ReleaseJson (Join-Path $pluginRelease 'manifest.json') $pluginManifest
    . (Join-Path $Root 'ClientTools/QuickTest-Plugin.ps1')
    [void](Get-QuickTestPackage $pluginRoot)
    foreach($name in @('coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll')){
        [IO.File]::WriteAllText((Join-Path $pluginRelease $name),'fixture runtime')
        $pluginManifest.Files+=@{Name=$name;SHA256=(Get-FileHash -LiteralPath (Join-Path $pluginRelease $name)).Hash}
    }
    $pluginManifest.Schema=2;$pluginManifest.Kind='QuickTestSelfContained'
    Save-ReleaseJson (Join-Path $pluginRelease 'manifest.json') $pluginManifest
    [void](Get-QuickTestPackage $pluginRoot)
    [IO.File]::WriteAllText((Join-Path $pluginRelease 'coreclr.dll'),'tampered')
    Must-Fail {Get-QuickTestPackage $pluginRoot} 'Tampered loader runtime accepted'
    [IO.File]::WriteAllText((Join-Path $pluginRelease 'coreclr.dll'),'fixture runtime')
    $pluginManifest.Files+=@{Name='../escape.dll';SHA256=('A'*64)}
    Save-ReleaseJson (Join-Path $pluginRelease 'manifest.json') $pluginManifest
    Must-Fail {Get-QuickTestPackage $pluginRoot} 'Plugin manifest traversal accepted'
    $pluginManifest.Files=@($pluginManifest.Files|Where-Object{$_.Name -ne '../escape.dll'})
    Save-ReleaseJson (Join-Path $pluginRelease 'manifest.json') $pluginManifest
    $pluginMock=@'
function Invoke-QuickTestPlugin {
    param($PluginRoot,$ClientRoot,$ResourceLog,$StartedAfterUtcTicks)
    $testPackageRoot=Split-Path -Parent (Split-Path -Parent $PluginRoot)
    if(![IO.File]::Exists((Join-Path $testPackageRoot 'client-launched'))){throw 'Plugin dispatched before client startup'}
    [IO.File]::AppendAllText((Join-Path $testPackageRoot 'plugin-loaded'),"loaded`n")
}
'@
    [IO.File]::WriteAllText((Join-Path $testRoot 'ClientTools/QuickTest-Plugin.ps1'),([IO.File]::ReadAllText((Join-Path $Root 'ClientTools/QuickTest-Plugin.ps1'))+"`n"+$pluginMock),[Text.UTF8Encoding]::new($true))
    $entry=Join-Path $testRoot 'Start-Game.ps1'
    & $shell -NoProfile -STA -File $entry -Root $testRoot -ClientDirectory $client -CheckOnly -NonInteractive
    Assert ($LASTEXITCODE -eq 0) 'Check-only failed'
    Assert (![IO.File]::Exists((Join-Path $testRoot 'runtime/game-start.lock'))) 'Check-only left the startup lock file'
    Assert (![IO.File]::Exists((Join-Path $testRoot 'runtime/next-ready.json'))) 'Check-only started server'
    Assert (![IO.File]::Exists((Join-Path $testRoot 'plugin-loaded'))) 'Check-only loaded plugin'
    $lease=[IO.File]::Open((Join-Path $testRoot 'runtime/game-start.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        & $shell -NoProfile -STA -File $entry -Root $testRoot -CheckOnly -NonInteractive
        Assert ($LASTEXITCODE -ne 0) 'Concurrent startup was not rejected'
    } finally {$lease.Dispose()}
    $before=[IO.File]::ReadAllText($config)
    [IO.File]::WriteAllText((Join-Path $testRoot 'fail-check'),'fail')
    & $shell -NoProfile -STA -File $entry -Root $testRoot -ClientDirectory $client -CheckOnly -NonInteractive
    Assert ($LASTEXITCODE -ne 0) 'Rejected compatibility check reported success'
    Assert (![IO.File]::Exists((Join-Path $testRoot 'runtime/game-start.lock'))) 'Failed startup left the startup lock file'
    Assert ([IO.File]::ReadAllText($config) -eq $before) 'Rejected compatibility check changed saved config'
    [IO.File]::Delete((Join-Path $testRoot 'fail-check'))
    [IO.File]::WriteAllText((Join-Path $testRoot 'session-read-fault'),'2')
    & $shell -NoProfile -STA -File $entry -Root $testRoot -NonInteractive -ProgressFile (Join-Path $testRoot 'progress.json')
    Assert ($LASTEXITCODE -eq 0) 'First orchestrated startup failed'
    Assert (![IO.File]::Exists((Join-Path $testRoot 'session-read-fault'))) 'Receipt read retries did not exercise both sharing and incomplete JSON failures'
    $ready=Read-ReleaseJson (Join-Path $testRoot 'runtime/next-ready.json')
    $testServer=Get-ReleaseServer $ready $testRoot
    Assert ($null -ne $testServer) 'Current server identity was not recognized'
    $progress=Read-ReleaseJson (Join-Path $testRoot 'progress.json')
    Assert ($progress.State -eq 'Complete' -and $progress.Percent -eq 100 -and $progress.BuildReused -and $progress.StartupSeconds -ge 0) 'Release progress did not finish'
    $hostOutput=Join-Path $testRoot ('runtime/logs/startup/'+$ready.RunId+'/server.stdout.log')
    [IO.File]::WriteAllText((Join-Path $testRoot 'emit-log'),'emit after launcher exit')
    $logDeadline=[DateTime]::UtcNow.AddSeconds(3)
    while([DateTime]::UtcNow -lt $logDeadline -and (Read-ActiveLog $hostOutput).IndexOf('HOST_LOG_AFTER_LAUNCHER_EXIT') -lt 0){Start-Sleep -Milliseconds 50}
    Assert ((Read-ActiveLog $hostOutput).Contains('HOST_LOG_AFTER_LAUNCHER_EXIT')) 'Host output was lost after launcher process exit'
    [IO.File]::Delete((Join-Path $testRoot 'emit-log'))
    $firstSession=Read-ReleaseJson (Join-Path $testRoot 'runtime/game-session.json')
    Assert ($firstSession.State -eq 'Watching') 'Exit watcher was not ready before startup completed'
    $firstWatcher=Get-Process -Id $firstSession.WatcherProcessId
    $null=$firstWatcher.Handle
    Assert (![IO.File]::Exists((Join-Path $testRoot 'runtime/game-start.lock'))) 'Successful startup left the startup lock file'
    Must-Fail {Wait-ReleaseReady $testRoot $testServer 'wrong-run-id' 1} 'Stale readiness was accepted'
    Assert ([IO.File]::Exists((Join-Path $testRoot 'client-launched'))) 'Client helper not invoked after readiness'
    Assert ([IO.File]::Exists((Join-Path $testRoot 'plugin-loaded'))) 'Plugin not dispatched after client startup'
    Assert ((Read-ReleaseJson (Join-Path $testRoot 'runtime/client-launch/runtime/config/instance.json')).client.localGmCommands -eq $true) 'Authorized GM bridge was not enabled'
    $native=(Read-ReleaseJson (Join-Path $testRoot 'runtime/client-launch/runtime/config/instance.json')).client.nativePartyNotices
    Assert ($native -is [bool] -and $native) 'Native party bridge must carry the verified boolean profile'
    $readyPath=Join-Path $testRoot 'runtime/next-ready.json'
    foreach($badProfile in @('missing','false','string')) {
        $invalid=Read-ReleaseJson $readyPath
        switch($badProfile) {
            'missing' {$invalid.PSObject.Properties.Remove('NativePartyNotices')}
            'false' {$invalid.NativePartyNotices=$false}
            'string' {$invalid.NativePartyNotices='true'}
        }
        Save-ReleaseJson $readyPath $invalid
        try {Must-Fail {Wait-ReleaseReady $testRoot $testServer $ready.RunId 5} ('Invalid native party profile accepted: '+$badProfile)}
        finally {Save-ReleaseJson $readyPath $ready}
    }
    $oldPid=$testServer.Id
    $foreignRoot=Join-Path $testRoot 'foreign'
    Assert ($null -eq (Get-ReleaseServer $ready $foreignRoot)) 'Foreign root accepted'
    $bad=$ready|Select-Object *;$bad.StartedUtcTicks=1
    Assert ($null -eq (Get-ReleaseServer $bad $testRoot)) 'Stale PID creation time accepted'
    [IO.File]::WriteAllText((Join-Path $testRoot 'gm-off'),'off')
    & $shell -NoProfile -STA -File $entry -Root $testRoot -NonInteractive -ProgressFile (Join-Path $testRoot 'progress.json')
    Assert ($LASTEXITCODE -eq 0) 'Repeated orchestrated startup failed'
    Assert ((Read-ReleaseJson (Join-Path $testRoot 'runtime/client-launch/runtime/config/instance.json')).client.localGmCommands -eq $false) 'Disabled GM bridge was enabled'
    Assert ((Read-ReleaseJson (Join-Path $testRoot 'runtime/client-launch/runtime/config/instance.json')).client.nativePartyNotices -eq $true) 'Restart lost the native party bridge'
    Assert ($testServer.HasExited) 'Previous server was not shut down before replacement'
    try { Assert ($firstWatcher.WaitForExit(10000)) 'Previous exit watcher leaked after server replacement' }
    finally {$firstWatcher.Dispose()}
    $testServer.Dispose();$testServer=$null
    $ready=Read-ReleaseJson (Join-Path $testRoot 'runtime/next-ready.json')
    Assert ($ready.ProcessId -ne $oldPid) 'Repeat launch reused the previous process'
    $sessionPath=Join-Path $testRoot 'runtime/game-session.json'
    $session=Read-ReleaseJson $sessionPath
    $testServer=Get-ReleaseServer $ready $testRoot
    $watcher=Get-Process -Id $session.WatcherProcessId
    $null=$watcher.Handle
    try {
        Must-Fail {Invoke-ReleaseExitWatch $testRoot 'stale-run'} 'Stale watcher accepted another run'
        $badSession=Read-ReleaseJson $sessionPath
        $badSession.Game.ProcessId=$PID;$badSession.Game.CreatedFileTime=1
        Save-ReleaseJson $sessionPath $badSession
        try { Must-Fail {Invoke-ReleaseExitWatch $testRoot $ready.RunId} 'Wrong game identity accepted' }
        finally { Save-ReleaseJson $sessionPath $session }
        Assert (!$testServer.HasExited) 'Rejected watcher stopped the server'
        # A real synthetic game exits on its own; the detached watcher must drain its server and exit.
        [IO.File]::WriteAllText((Join-Path $testRoot 'client-process/runtime/stop.request'),'exit game')
        Assert ($testServer.WaitForExit(15000)) 'Normal game exit left the server running'
        Assert ($watcher.WaitForExit(10000)) 'Exit watcher did not finish after shutdown'
        Assert ((Read-ReleaseJson $sessionPath).State -eq 'Stopped') 'Graceful stop not recorded'
        Assert ((Read-ReleaseJson $sessionPath).GameExit.ExitCode -eq 0) 'Observed synthetic game exit code was not retained'
        Assert ((Read-ReleaseJson $sessionPath).GameExit.Hex -eq '00000000') 'Game exit code hexadecimal value was not retained'
        Assert (![IO.File]::Exists((Join-Path $testRoot 'runtime/game-start.lock'))) 'Game exit left the startup lock file'
    } finally { $watcher.Dispose();$testServer.Dispose();$testServer=$null }
    & $shell -NoProfile -STA -File $entry -Root $testRoot -NonInteractive -ProgressFile (Join-Path $testRoot 'progress.json')
    Assert ($LASTEXITCODE -eq 0) 'Startup after normal game exit failed'
    $ready=Read-ReleaseJson (Join-Path $testRoot 'runtime/next-ready.json')
    function Get-ReleasePortOwners { [pscustomobject]@{OwningProcess=$PID} }
    Must-Fail {Stop-ReleaseBlockingServers} 'Unknown port owner was accepted'
    function Get-ReleasePortOwners { [pscustomobject]@{OwningProcess=$ready.ProcessId} }
    Stop-ReleaseBlockingServers
    Assert ($null -eq (Get-ReleaseServer $ready $testRoot)) 'Verified conflicting server was not stopped'
    Remove-Item Function:Get-ReleasePortOwners
    Stop-ReleaseClient $client
    $fakeClient=Start-Process -FilePath (Join-Path $client 'DNF.exe') -ArgumentList ('--root '+(Quote-ReleaseArgument (Join-Path $testRoot 'client-process'))) -WindowStyle Hidden -PassThru
    try {
        $null=$fakeClient.Handle
        Must-Fail {Assert-ReleaseClientIdle $client} 'Running matching client accepted'
        Stop-ReleaseClient $client
        Assert ($fakeClient.HasExited) 'Selected client leftover was not stopped'
    } finally {if(!$fakeClient.HasExited){$fakeClient.Kill();$fakeClient.WaitForExit()};$fakeClient.Dispose()}
    [IO.File]::WriteAllText((Join-Path $testRoot 'fail-server'),'fail')
    $before=[IO.File]::ReadAllText((Join-Path $testRoot 'client-launched'))
    $savedPreference=$ErrorActionPreference
    try {$ErrorActionPreference='Continue';$failureOutput=@(& $shell -NoProfile -STA -File $entry -Root $testRoot -NonInteractive -ProgressFile (Join-Path $testRoot 'progress.json') 2>&1);$failureExit=$LASTEXITCODE}
    finally {$ErrorActionPreference=$savedPreference}
    Assert ($failureExit -ne 0) 'Server failure reported success'
    $progress=Read-ReleaseJson (Join-Path $testRoot 'progress.json')
    Assert ($progress.State -eq 'Failed' -and $progress.Percent -eq 50 -and $progress.Detail -match '9') 'Release failure lost stage or detail'
    $failureText=($failureOutput|ForEach-Object{[string]$_}) -join "`n"
    Assert ($failureText.Contains('服务端启动失败') -and $failureText.Contains((Join-Path $testRoot 'runtime/logs/startup/'))) 'Early exit masked its startup error or exact log directory'
    Assert (!$failureText.Contains('null-valued expression')) 'Cleanup replaced the original startup failure'
    Assert ([IO.File]::ReadAllText((Join-Path $testRoot 'client-launched')) -eq $before) 'Client launched after server failure'
    $failedLogs=@(Get-ChildItem -LiteralPath (Join-Path $testRoot 'runtime/logs/startup') -Recurse -Filter 'server.stderr.log' | Where-Object {[IO.File]::ReadAllText($_.FullName).Contains('SYNTHETIC_RELEASE_STARTUP_FAILURE')})
    Assert ($failedLogs.Count -eq 1) 'Early host failure stderr was not retained in its independent startup log'
    Write-Host ('PASS: Release selection, cancellation, validation, startup ordering, normal game exit, lock cleanup, restart, watcher identity and failure boundaries. Evidence: '+$testRoot)
} finally {
    if($testServer){$testServer.Dispose()}
    $ready=Read-ReleaseJson (Join-Path $testRoot 'runtime/next-ready.json')
    if($ready){Stop-ReleaseServer $testRoot $ready}
    Stop-ReleaseClient $client
}
