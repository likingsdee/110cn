[CmdletBinding()]
param([string]$Root='', [string]$Work='', [switch]$SkipTimeout)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -gt 5){
    $fixtureShell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $fixtureArguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Root',$Root,'-Work',$Work)
    if($SkipTimeout){$fixtureArguments+='-SkipTimeout'}
    & $fixtureShell @fixtureArguments
    exit $LASTEXITCODE
}
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
if(!$Work){$Work=Join-Path $Root ('Work/QuickTestPluginTests/'+[guid]::NewGuid().ToString('N'))}
$Work=[IO.Path]::GetFullPath($Work).TrimEnd('\','/')
if(!$Work.StartsWith((Join-Path $Root 'Work')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Fixture output must be isolated under Root/Work.'}
for($fixturePath= $Work;$fixturePath;$fixturePath=[IO.Path]::GetDirectoryName($fixturePath)){
    if((Test-Path -LiteralPath $fixturePath) -and ((Get-Item -LiteralPath $fixturePath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Fixture paths cannot contain reparse points.'}
}
if(Test-Path -LiteralPath $Work){throw 'Use a new fixture output directory.'}
[IO.Directory]::CreateDirectory($Work)|Out-Null
$utf8=[Text.UTF8Encoding]::new($false)
$clock=[Diagnostics.Stopwatch]::StartNew()
$checks=[Collections.Generic.List[string]]::new()
$owned=[Collections.Generic.List[object]]::new()
$launches=[Collections.Generic.List[object]]::new()
$failure=$null;$watcher=$null;$budget=$null
$scriptUnderTest=Join-Path $Root 'ClientTools/QuickTest-Plugin.ps1'
$sourceHash=(Get-FileHash -LiteralPath $scriptUnderTest -Algorithm SHA256).Hash
$os=Get-CimInstance Win32_OperatingSystem
$available=[ordered]@{FreePhysicalMiB=[Math]::Round($os.FreePhysicalMemory/1024,2);FreeVirtualMiB=[Math]::Round($os.FreeVirtualMemory/1024,2)}
if($os.FreePhysicalMemory -lt 700*1024 -or $os.FreeVirtualMemory -lt 700*1024){throw 'Fixture requires at least 700 MiB of available physical and virtual memory.'}
function Write-FixtureJson([string]$Path,$Value){[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth 8),$utf8)}
function Quote-FixtureArgument([string]$Value){if($Value.Contains('"')){throw 'Invalid fixture argument.'};return '"'+($Value -replace '(\\+)$','$1$1')+'"'}
function Assert-Fixture([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$checks.Add($Message)}
function Check-FixtureBudget{
    if($clock.Elapsed.TotalSeconds -gt 90){throw 'Fixture exceeded 90 seconds.'}
    if(Test-Path -LiteralPath (Join-Path $Work 'budget-exceeded.txt')){throw [IO.File]::ReadAllText((Join-Path $Work 'budget-exceeded.txt'))}
}
function Retain-FixtureProcess($Process){
    # Never open or otherwise prime the process object returned to production.
    # The independent record keeps fixture cleanup separate from PS5 ExitCode.
    $retained=Get-Process -Id $Process.Id -ErrorAction Stop;$null=$retained.Handle
    $identity=[pscustomobject]@{ProcessId=$retained.Id;Path=$retained.Path;CreatedFileTime=$retained.StartTime.ToUniversalTime().ToFileTimeUtc()}
    if(!$identity.Path -or !$identity.CreatedFileTime){$retained.Dispose();throw 'Fixture process identity incomplete.'}
    $owned.Add([pscustomobject]@{Process=$retained;Identity=$identity})
    return $identity
}
function Stop-FixtureProcess($Record){
    if($Record.Process.HasExited){return}
    $live=Get-Process -Id $Record.Identity.ProcessId -ErrorAction Stop
    try{
        if($live.Path -ne $Record.Identity.Path -or $live.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $Record.Identity.CreatedFileTime){throw 'Refusing cleanup because fixture process identity changed.'}
        $live.Kill()
        if(!$Record.Process.WaitForExit(3000)){throw 'Fixture process did not stop.'}
    }finally{$live.Dispose()}
}
function New-FixturePackage([string]$Name,[string]$Behavior='exit=0'){
    $packageRoot=Join-Path $Work $Name;$release=Join-Path $packageRoot 'releases/release_1'
    [IO.Directory]::CreateDirectory($release)|Out-Null
    [IO.File]::Copy($helperPath,(Join-Path $release 'QuickTestLoader.exe'))
    foreach($name in @('DNF100QuickTest.dll','QuickTestLoader.dll','QuickTestLoader.deps.json','QuickTestLoader.runtimeconfig.json')){[IO.File]::WriteAllText((Join-Path $release $name),'SYNTHETIC_FIXTURE_'+$name,$utf8)}
    [IO.File]::WriteAllText((Join-Path $release 'loader-behavior.txt'),$Behavior,$utf8)
    $rows=@('DNF100QuickTest.dll','QuickTestLoader.exe','QuickTestLoader.dll','QuickTestLoader.deps.json','QuickTestLoader.runtimeconfig.json')|ForEach-Object{[ordered]@{Name=$_;SHA256=(Get-FileHash -LiteralPath (Join-Path $release $_) -Algorithm SHA256).Hash}}
    Write-FixtureJson (Join-Path $packageRoot 'current.json') @{Schema=1;Release='release_1'}
    Write-FixtureJson (Join-Path $release 'manifest.json') @{Schema=1;Files=$rows}
    return [pscustomobject]@{Root=$packageRoot;Release=$release;Loader=(Join-Path $release 'QuickTestLoader.exe');Dll=(Join-Path $release 'DNF100QuickTest.dll')}
}
function New-FixtureResourceLog([string]$Name,[long]$Created=$gameIdentity.CreatedFileTime,[string]$Image=$gameIdentity.Path,[int]$ProcessId=$gameIdentity.ProcessId,[switch]$NoMusic,[switch]$NoNpk,[switch]$NoStartup,[switch]$Duplicate){
    $lines=[Collections.Generic.List[string]]::new();$stamp=[DateTime]::UtcNow.ToString('o')
    $record=$stamp+' OWNED_CHILD pid='+$ProcessId+' parent='+$PID+' createdFileTime='+$Created+' image='+$Image+' client=True'
    $lines.Add($record);if($Duplicate){$lines.Add($record)}
    if(!$NoMusic){$lines.Add($stamp+' MUSIC_ABSOLUTE_PATH_READY pid='+$ProcessId+' root='+$client)}
    if(!$NoNpk){$lines.Add($stamp+' NPK_ABSOLUTE_PATH_READY pid='+$ProcessId+' root='+$client)}
    if(!$NoStartup){$lines.Add($stamp+' RESOURCE_STARTUP_READY clients=1 elapsedMs=1; synthetic=True')}
    $path=Join-Path $Work ($Name+'.resource.log');[IO.File]::WriteAllText($path,($lines -join "`r`n")+"`r`n",$utf8);return $path
}
function Expect-FixtureRejection([string]$Name,[scriptblock]$Action){
    Check-FixtureBudget;$before=$launches.Count;$rejected=$false
    try{& $Action}catch{$rejected=$true}
    Assert-Fixture $rejected ($Name+' is rejected')
    Assert-Fixture ($launches.Count -eq $before) ($Name+' starts no loader')
}
function Read-FixtureStatus($Package){
    $files=@(Get-ChildItem -LiteralPath (Join-Path $Package.Root 'Logs') -Filter 'autostart-*.json')
    if($files.Count -ne 1){throw 'Expected exactly one durable autostart status.'}
    return Get-Content -LiteralPath $files[0].FullName -Raw | ConvertFrom-Json
}

try{
    # An independent hidden watchdog samples only this new fixture process tree.
    # It does not query process names, client directories, running games or servers.
    $watchScript=Join-Path $Work 'watch-budget.ps1'
    $watchSource=@'
param([string]$RootPid,[long]$RootBirth,[string]$Work)
$ErrorActionPreference='Stop';$watch=[Diagnostics.Stopwatch]::StartNew();$peakWs=0L;$peakPrivate=0L;$peakCount=0;$samples=0;$peakSnapshot=@();$lastSampleMs=0L;$largestSampleGapMs=0L
$identities=@{};$failure=$null
function Get-OwnedIdentity([int]$Id){
    try{$process=Get-Process -Id $Id -ErrorAction Stop;$null=$process.Handle;return @{Process=$process;Id=$Id;Path=$process.Path;Birth=$process.StartTime.ToUniversalTime().ToFileTimeUtc()}}catch{return $null}
}
$original=Get-OwnedIdentity ([int]$RootPid)
if(!$original -or $original.Birth -ne $RootBirth){throw 'Fixture root process identity changed.'}
$identities[[int]$RootPid]=$original
try{
    while(!(Test-Path -LiteralPath (Join-Path $Work 'budget-stop.request'))){
        $queue=[Collections.Generic.Queue[int]]::new();$queue.Enqueue([int]$RootPid);$seen=@{};$working=0L;$private=0L;$count=0;$snapshot=@()
        while($queue.Count){
            $id=$queue.Dequeue();if($seen.ContainsKey($id)){continue};$seen[$id]=$true
            if(!$identities.ContainsKey($id)){continue};$record=$identities[$id]
            if($record.Process.HasExited){continue}
            $record.Process.Refresh();$working+=$record.Process.WorkingSet64;$private+=$record.Process.PrivateMemorySize64;$count++;$snapshot+=@{ProcessId=$id;Path=$record.Path;CreatedFileTime=[string]$record.Birth}
            foreach($child in @(Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$id))){
                $childId=[int]$child.ProcessId
                if(!$identities.ContainsKey($childId)){$identity=Get-OwnedIdentity $childId;if($identity -and $identity.Birth -ge $RootBirth){$identities[$childId]=$identity}}
                if($identities.ContainsKey($childId)){$queue.Enqueue($childId)}
            }
        }
        $sampleMs=$watch.ElapsedMilliseconds;if($samples){$largestSampleGapMs=[Math]::Max($largestSampleGapMs,$sampleMs-$lastSampleMs)};$lastSampleMs=$sampleMs
        $samples++;$peakWs=[Math]::Max($peakWs,$working);$peakPrivate=[Math]::Max($peakPrivate,$private);if($count -gt $peakCount){$peakCount=$count;$peakSnapshot=$snapshot}
        if($working -gt 700MB -or $watch.Elapsed.TotalSeconds -gt 90){
            $failure='Fixture process-tree budget exceeded: '+$working+' bytes, '+$count+' processes, '+$watch.Elapsed.TotalSeconds+' seconds.'
            [IO.File]::WriteAllText((Join-Path $Work 'budget-exceeded.txt'),$failure)
            # Stop only retained child identities from this synthetic fixture.
            foreach($record in @($identities.Values|Where-Object{$_.Id -ne [int]$RootPid -and $_.Id -ne $PID}|Sort-Object Birth -Descending)){
                if($record.Process.HasExited){continue};$live=Get-OwnedIdentity $record.Id
                if($live){try{if($live.Path -eq $record.Path -and $live.Birth -eq $record.Birth){$live.Process.Kill();[void]$live.Process.WaitForExit(3000)}}finally{$live.Process.Dispose()}}
            }
            break
        }
        if($original.Process.HasExited){break};Start-Sleep -Milliseconds 250
    }
}catch{$failure=$_.Exception.Message}
finally{
    $result=[ordered]@{PeakWorkingSetBytes=$peakWs;PeakPrivateBytes=$peakPrivate;PeakProcessCount=$peakCount;PeakProcessSnapshot=$peakSnapshot;Samples=$samples;MinimumIntervalMilliseconds=250;LargestObservedSampleGapMilliseconds=$largestSampleGapMs;MeasurementScope='Sampled new fixture PowerShell process and its descendants, including watchdog and compiler';Failure=$failure}
    [IO.File]::WriteAllText((Join-Path $Work 'budget-result.json'),($result|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
    foreach($record in $identities.Values){$record.Process.Dispose()}
}
'@
    [IO.File]::WriteAllText($watchScript,$watchSource,$utf8)
    $watchArguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$watchScript,'-RootPid',[string]$PID,'-RootBirth',[string](Get-Process -Id $PID).StartTime.ToUniversalTime().ToFileTimeUtc(),'-Work',$Work)
    $watcher=Microsoft.PowerShell.Management\Start-Process -FilePath (Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe') -ArgumentList (($watchArguments|ForEach-Object{Quote-FixtureArgument $_}) -join ' ') -WindowStyle Hidden -PassThru
    [void](Retain-FixtureProcess $watcher)
    $helperPath=Join-Path $Work 'SyntheticQuickTestHelper.exe'
    $source=@'
using System;
using System.IO;
using System.Threading;
public static class SyntheticQuickTestHelper {
    public static int Main(string[] args) {
        string image=typeof(SyntheticQuickTestHelper).Assembly.Location;
        string root=Path.GetDirectoryName(image);
        if(String.Equals(Path.GetFileName(image),"DNF.exe",StringComparison.OrdinalIgnoreCase)) {
            File.WriteAllText(Path.Combine(root,"game-ready.txt"),"SYNTHETIC_FIXTURE");
            Thread.Sleep(120000);return 0;
        }
        string[] encoded=new string[args.Length];
        for(int i=0;i<args.Length;i++)encoded[i]=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(args[i]));
        File.WriteAllLines(Path.Combine(root,"received-args.txt"),encoded);
        Console.Out.WriteLine("SYNTHETIC_LOADER_STDOUT");Console.Error.WriteLine("SYNTHETIC_LOADER_STDERR");
        string behavior=File.ReadAllText(Path.Combine(root,"loader-behavior.txt")).Trim();
        if(behavior.StartsWith("sleep=")){Thread.Sleep(Int32.Parse(behavior.Substring(6)));return 0;}
        Thread.Sleep(350);return Int32.Parse(behavior.Substring(5));
    }
}
'@
    Add-Type -TypeDefinition $source -Language CSharp -OutputAssembly $helperPath -OutputType WindowsApplication
    Check-FixtureBudget
    $client=Join-Path $Work 'synthetic client with spaces';[IO.Directory]::CreateDirectory($client)|Out-Null
    [IO.File]::Copy($helperPath,(Join-Path $client 'DNF.exe'))
    $startedAfter=[DateTime]::UtcNow.Ticks
    $game=Microsoft.PowerShell.Management\Start-Process -FilePath (Join-Path $client 'DNF.exe') -WorkingDirectory $client -WindowStyle Hidden -PassThru
    $gameIdentity=Retain-FixtureProcess $game
    $deadline=[DateTime]::UtcNow.AddSeconds(5)
    while(!(Test-Path -LiteralPath (Join-Path $client 'game-ready.txt'))){Check-FixtureBudget;if($game.HasExited -or [DateTime]::UtcNow -ge $deadline){throw 'Synthetic game readiness failed.'};Start-Sleep -Milliseconds 50}
    $validLog=New-FixtureResourceLog 'valid'
    . $scriptUnderTest
    # Interpose only to record real loader launches; execute the real PS5 cmdlet.
    function Start-Process {
        param([string]$FilePath,[string]$ArgumentList,[string]$WorkingDirectory,[string]$WindowStyle,[switch]$PassThru,[string]$RedirectStandardOutput,[string]$RedirectStandardError,[string]$Verb)
        if(![IO.Path]::GetFullPath($FilePath).StartsWith($Work+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Fixture refuses any non-fixture process launch.'}
        if($script:probeReleasePins){
            foreach($name in @('DNF100QuickTest.dll','QuickTestLoader.exe','QuickTestLoader.dll','QuickTestLoader.deps.json','QuickTestLoader.runtimeconfig.json')){
                $writeRejected=$false;$probe=$null
                try{$probe=[IO.File]::Open((Join-Path $WorkingDirectory $name),[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::Read)}catch [IO.IOException]{$writeRejected=$true}finally{if($probe){$probe.Dispose()}}
                Assert-Fixture $writeRejected ('Release file is pinned against writes while launching: '+$name)
            }
        }
        $invocation=[pscustomobject]@{FilePath=$FilePath;Arguments=$ArgumentList;WorkingDirectory=$WorkingDirectory;WindowStyle=$WindowStyle;Verb=$Verb;ProcessId=0}
        $process=Microsoft.PowerShell.Management\Start-Process @PSBoundParameters
        $identity=Retain-FixtureProcess $process;$invocation.ProcessId=$identity.ProcessId;$launches.Add($invocation)
        return $process
    }
    $package=New-FixturePackage 'success package'
    $script:probeReleasePins=$true
    Invoke-QuickTestPlugin -PluginRoot $package.Root -ClientRoot $client -ResourceLog $validLog -StartedAfterUtcTicks $startedAfter
    $script:probeReleasePins=$false
    $status=Read-FixtureStatus $package
    Assert-Fixture ($status.State -eq 'Loaded' -and $null -ne $status.ExitCode -and $status.ExitCode -eq 0 -and !$status.FeaturesInitiallyEnabled -and $status.ClientUI -eq 'NOT_OBSERVED') 'Real Start-Process completion records exit 0, Loaded and initial OFF without claiming client UI'
    $actual=@([IO.File]::ReadAllLines((Join-Path $package.Release 'received-args.txt'))|ForEach-Object{[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($_))})
    $expected=@('--client-dir',$client,'--dll',$package.Dll,'--pid',[string]$gameIdentity.ProcessId,'--created-filetime',[string]$gameIdentity.CreatedFileTime,'--in-place','--no-follow')
    Assert-Fixture (($actual -join [char]0) -ceq ($expected -join [char]0)) 'Real PS5 process receives exact PID, FILETIME, paths, in-place and no-follow arguments'
    Assert-Fixture ($launches[0].WindowStyle -eq 'Hidden' -and $launches[0].WorkingDirectory -eq $package.Release) 'Loader launch is hidden and uses pinned release working directory'
    $released=[IO.File]::Open($package.Dll,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None);$released.Dispose()
    Assert-Fixture $true 'Release pin handles are disposed after loader completion'
    Assert-Fixture (!$game.HasExited) 'Successful plugin invocation leaves the synthetic game running'
    foreach($case in @(
        @{Name='old-start';Log=(New-FixtureResourceLog 'old-start' -Created ([DateTime]::UtcNow.AddMinutes(-5).ToFileTimeUtc()))},
        @{Name='other-path';Log=(New-FixtureResourceLog 'other-path' -Image (Join-Path $Work 'other/DNF.exe'))},
        @{Name='no-music';Log=(New-FixtureResourceLog 'no-music' -NoMusic)},
        @{Name='no-npk';Log=(New-FixtureResourceLog 'no-npk' -NoNpk)},
        @{Name='no-startup';Log=(New-FixtureResourceLog 'no-startup' -NoStartup)},
        @{Name='duplicate-game';Log=(New-FixtureResourceLog 'duplicate-game' -Duplicate)},
        @{Name='wrong-filetime';Log=(New-FixtureResourceLog 'wrong-filetime' -Created ($gameIdentity.CreatedFileTime+1))}
    )){
        $rejectedPackage=New-FixturePackage $case.Name
        Expect-FixtureRejection $case.Name {Invoke-QuickTestPlugin -PluginRoot $rejectedPackage.Root -ClientRoot $client -ResourceLog $case.Log -StartedAfterUtcTicks $startedAfter}
        Assert-Fixture ((Read-FixtureStatus $rejectedPackage).State -eq 'Failed') ($case.Name+' leaves a durable Failed status')
    }
    foreach($caseName in @('manifest-count','manifest-name','manifest-hash','file-tamper','release-traversal')){
        $rejectedPackage=New-FixturePackage $caseName
        $manifestPath=Join-Path $rejectedPackage.Release 'manifest.json';$manifest=Get-Content -LiteralPath $manifestPath -Raw|ConvertFrom-Json
        switch($caseName){
            'manifest-count' {$manifest.Files=@($manifest.Files)[0..3];Write-FixtureJson $manifestPath $manifest}
            'manifest-name' {$manifest.Files[0].Name='unknown.dll';Write-FixtureJson $manifestPath $manifest}
            'manifest-hash' {$manifest.Files[0].SHA256='invalid';Write-FixtureJson $manifestPath $manifest}
            'file-tamper' {[IO.File]::AppendAllText($rejectedPackage.Dll,'TAMPERED',$utf8)}
            'release-traversal' {Write-FixtureJson (Join-Path $rejectedPackage.Root 'current.json') @{Schema=1;Release='../outside'}}
        }
        Expect-FixtureRejection $caseName {Invoke-QuickTestPlugin -PluginRoot $rejectedPackage.Root -ClientRoot $client -ResourceLog $validLog -StartedAfterUtcTicks $startedAfter}
        Assert-Fixture ((Read-FixtureStatus $rejectedPackage).State -eq 'Failed') ($caseName+' leaves a durable Failed status')
    }
    $failedPackage=New-FixturePackage 'loader-failure' 'exit=23';$failed=$false
    try{Invoke-QuickTestPlugin -PluginRoot $failedPackage.Root -ClientRoot $client -ResourceLog $validLog -StartedAfterUtcTicks $startedAfter}catch{$failed=$true}
    $status=Read-FixtureStatus $failedPackage
    Assert-Fixture ($failed -and $status.State -eq 'Failed' -and $null -ne $status.ExitCode -and $status.ExitCode -eq 23 -and $status.Error -like '*exit 23*') 'Real Start-Process completion records exit 23 and preserves exact error in durable status'
    Assert-Fixture (!$game.HasExited) 'Loader failure preserves the synthetic game'
    if(!$SkipTimeout){
        Check-FixtureBudget;$timeoutPackage=New-FixturePackage 'loader-timeout' 'sleep=120000';$timeout=$false;$timeoutWatch=[Diagnostics.Stopwatch]::StartNew()
        try{Invoke-QuickTestPlugin -PluginRoot $timeoutPackage.Root -ClientRoot $client -ResourceLog $validLog -StartedAfterUtcTicks $startedAfter}catch{$timeout=$_.Exception.Message -like '*timed out*'}
        $status=Read-FixtureStatus $timeoutPackage
        Assert-Fixture ($timeout -and $status.State -eq 'Failed' -and $timeoutWatch.Elapsed.TotalSeconds -ge 44 -and $timeoutWatch.Elapsed.TotalSeconds -lt 55) 'Actual 45-second deadline kills the exact loader and records timeout'
        $timedOut=@($owned|Where-Object{$_.Identity.ProcessId -eq $launches[$launches.Count-1].ProcessId})[0]
        Assert-Fixture ($timedOut.Process.HasExited -and !$game.HasExited) 'Timeout leaves no loader while preserving the synthetic game'
    }
    Check-FixtureBudget
    Assert-Fixture ((Get-FileHash -LiteralPath $scriptUnderTest -Algorithm SHA256).Hash -eq $sourceHash) 'Implementation source did not change during this fixture run'
}catch{$failure=$_.Exception.ToString()}
finally{
    foreach($record in $owned){if($watcher -and $record.Identity.ProcessId -eq $watcher.Id){continue};try{Stop-FixtureProcess $record}catch{if(!$failure){$failure=$_.Exception.ToString()}}}
    [IO.File]::WriteAllText((Join-Path $Work 'budget-stop.request'),'stop',$utf8)
    if($watcher){if(!$watcher.WaitForExit(10000)){try{$watcherRecord=@($owned|Where-Object{$_.Identity.ProcessId -eq $watcher.Id})[0];Stop-FixtureProcess $watcherRecord}catch{if(!$failure){$failure=$_.Exception.ToString()}}}}
    if(Test-Path -LiteralPath (Join-Path $Work 'budget-result.json')){$budget=Get-Content -LiteralPath (Join-Path $Work 'budget-result.json') -Raw|ConvertFrom-Json;if($budget.Failure -and !$failure){$failure=$budget.Failure}}
    $cleanup=@($owned|ForEach-Object{[ordered]@{ProcessId=$_.Identity.ProcessId;Path=$_.Identity.Path;CreatedFileTime=[string]$_.Identity.CreatedFileTime;Exited=$_.Process.HasExited}})
    foreach($record in $owned){$record.Process.Dispose()}
    $result=[ordered]@{Schema=1;Outcome=$(if($failure){'Failed'}else{'Passed'});FixtureKind='SYNTHETIC_ISOLATED_PROCESSES';PowerShell=$PSVersionTable.PSVersion.ToString();ScriptPath=$scriptUnderTest;ScriptSHA256=$sourceHash;ElapsedSeconds=[Math]::Round($clock.Elapsed.TotalSeconds,3);Budget=@{Seconds=90;ProcessCount=$null;WorkingSetMiB=700};InitialAvailableMemory=$available;MeasuredProcessTree=$budget;Checks=@($checks);TimeoutTest=$(if($SkipTimeout){'NOT_RUN'}else{'RUN'});ClientUI='NOT_OBSERVED';RealGameStarted=$false;RealServerStarted=$false;Processes=$cleanup;Launches=@($launches);Failure=$failure}
    Write-FixtureJson (Join-Path $Work 'result.json') $result
}
Write-Host ('QuickTestPlugin fixture '+$result.Outcome+'; checks='+$checks.Count+'; result='+(Join-Path $Work 'result.json'))
if($failure){throw $failure}
