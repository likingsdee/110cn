[CmdletBinding()]
param(
    [string]$Root = '',
    [Parameter(Mandatory=$true)][string]$PackagePath,
    [string]$WorkRoot = ''
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'This integration check requires Windows x64.' }
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1') -ErrorAction Stop
$testDriverSHA256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
$Root = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$PackagePath = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($PackagePath)) { $PackagePath } else { Join-Path $Root $PackagePath })).TrimEnd('\','/')
if (!$WorkRoot) { $WorkRoot = Join-Path $Root 'Work/ClientToolsTests' }
$WorkRoot = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($WorkRoot)) { $WorkRoot } else { Join-Path $Root $WorkRoot })).TrimEnd('\','/')
$runId = [guid]::NewGuid().ToString('N')
$runDirectory = Join-Path $WorkRoot $runId
$fixture = Join-Path $runDirectory 'fixture'
$client = Join-Path $fixture 'client'
$isolatedRoot = Join-Path $fixture 'repository'
$utf8 = [Text.UTF8Encoding]::new($false)
$clock = [Diagnostics.Stopwatch]::StartNew()
$checks = [Collections.Generic.List[object]]::new()
$processRuns = [Collections.Generic.List[object]]::new()
$sourceHashes = [Collections.Generic.List[object]]::new()
$failure = $null
$manifest = $null
$inputHashes = @()
$maximumFixtureBytes = 0L
$cleanupCompleted = $false
$windowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'

function Assert-TestCondition([bool]$Condition,[string]$Message) {
    if (!$Condition) { throw $Message }
}
function Assert-TestDeadline {
    if ($clock.Elapsed.TotalSeconds -ge 180) { throw 'Client tools integration checks exceeded the 180-second total budget.' }
}
function Assert-TestNoReparse([string]$Path) {
    for ($current = [IO.Path]::GetFullPath($Path); $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw ('Integration check paths cannot contain reparse points: ' + $current)
        }
    }
}
function Write-TestJson([string]$Path,$Value) {
    [IO.File]::WriteAllText($Path,($Value | ConvertTo-Json -Depth 12),$utf8)
}
function Invoke-TestStep([string]$Name,[scriptblock]$Body) {
    Assert-TestDeadline
    $stepClock = [Diagnostics.Stopwatch]::StartNew()
    try {
        & $Body
        Assert-TestDeadline
        $checks.Add([ordered]@{Name=$Name;Outcome='Passed';ElapsedSeconds=$stepClock.Elapsed.TotalSeconds})
        Write-Host ('PASS ' + $Name)
    } catch {
        $checks.Add([ordered]@{Name=$Name;Outcome='Failed';ElapsedSeconds=$stepClock.Elapsed.TotalSeconds;Failure=$_.Exception.Message})
        throw
    }
}
function Assert-TestRejected([scriptblock]$Body,[string]$Name) {
    $rejected = $false
    try { & $Body | Out-Null } catch { $rejected = $true }
    Assert-TestCondition $rejected ($Name + ' unexpectedly accepted invalid input.')
}
function Quote-TestArgument([string]$Value) {
    if ($Value.Contains('"')) { throw 'A test path cannot contain a quotation mark.' }
    return '"' + ($Value -replace '(\\+)$','$1$1') + '"'
}
function Test-OwnedFixtureProcessIdentity($Process,[int]$ProcessId,[long]$CreatedUtcTicks,[string]$ExecutablePath) {
    if ($Process.HasExited) { return $false }
    try {
        Assert-TestCondition ($Process.Id -eq $ProcessId -and $Process.StartTime.ToUniversalTime().Ticks -eq $CreatedUtcTicks -and
            [string]::Equals($Process.MainModule.FileName,$ExecutablePath,[StringComparison]::OrdinalIgnoreCase)) 'The retained fixture process identity changed.'
        $Process.Refresh()
    } catch {
        if ($Process.HasExited) { return $false }
        throw
    }
    return !$Process.HasExited
}
function Wait-TestConsoleHosts($Entries,[switch]$Cancellation) {
    foreach ($entry in $Entries) {
        $consoleHostProcess = $entry.Process
        if (!$consoleHostProcess.HasExited) {
            [void](Test-OwnedFixtureProcessIdentity $consoleHostProcess $entry.ProcessId $entry.CreatedUtcTicks $entry.ExecutablePath)
            if (!$consoleHostProcess.WaitForExit(5000)) {
                Assert-TestCondition (Test-OwnedFixtureProcessIdentity $consoleHostProcess $entry.ProcessId $entry.CreatedUtcTicks $entry.ExecutablePath) 'Refusing to stop an unverifiable Windows console host.'
                $consoleHostProcess.Kill()
                $entry.Record.TerminatedAfterDrainTimeout = $true
                Assert-TestCondition ($consoleHostProcess.WaitForExit(5000)) 'The owned Windows console host did not exit after cancellation.'
                $entry.Record.Exited = $true
                if (!$Cancellation) { throw 'The owned Windows console host remained alive more than 5 seconds after its parent exited.' }
            }
        }
        $entry.Record.Exited = $consoleHostProcess.HasExited
        if ($entry.Record.Exited) { $entry.Record.ExitCode = $consoleHostProcess.ExitCode }
    }
}
function Invoke-TestProcess([string]$Name,[string]$Executable,[string[]]$Arguments) {
    Assert-TestDeadline
    $timeoutMilliseconds = [int][Math]::Min(60000,180000-$clock.ElapsedMilliseconds)
    $executablePath = [IO.Path]::GetFullPath($Executable)
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $executablePath
    $start.Arguments = (($Arguments | ForEach-Object { Quote-TestArgument $_ }) -join ' ')
    $start.WorkingDirectory = $fixture
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $operationClock = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $processId = $process.Id
    $createdTicks = $process.StartTime.ToUniversalTime().Ticks
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $stdout = $null
    $stderr = $null
    $consoleHostPath = [IO.Path]::GetFullPath((Join-Path $env:SystemRoot 'System32/conhost.exe'))
    $consoleHostEntries = [Collections.Generic.List[object]]::new()
    $record = [ordered]@{Name=$Name;ProcessId=$processId;ExecutablePath=$executablePath;CreatedUtcTicks=[string]$createdTicks;
        ExitCode=$null;ElapsedSeconds=0;PeakWorkingSetBytes=0L;PeakPrivateBytes=0L;PeakProcessCount=0;Samples=0;
        PeakDriverWorkingSetBytes=0L;PeakDriverPrivateBytes=0L;SamplingMilliseconds=200;Exited=$false;
        MemoryScope='OwnedRootAndVerifiedWindowsConsoleHost';
        Descendants=@();StdoutPath=(Join-Path $runDirectory ($Name+'.stdout.log'));StderrPath=(Join-Path $runDirectory ($Name+'.stderr.log'));
        OutputCaptureErrors=@();OutputTruncated=$false}
    try {
        while (!$process.HasExited) {
            try {
                Assert-TestCondition ($process.Id -eq $processId -and $process.StartTime.ToUniversalTime().Ticks -eq $createdTicks -and
                    [string]::Equals($process.MainModule.FileName,$executablePath,[StringComparison]::OrdinalIgnoreCase)) 'The owned test process identity changed.'
                $process.Refresh()
            } catch {
                if ($process.HasExited) { break }
                throw
            }
            if ($process.HasExited) { break }
            $record.Samples++
            $treeWorkingSet = $process.WorkingSet64
            $treePrivateBytes = $process.PrivateMemorySize64
            $treeProcessCount = 1
            $parentFilter = 'ParentProcessId = ' + $processId
            foreach ($entry in $consoleHostEntries) {
                if (!$entry.Process.HasExited) { $parentFilter += ' OR ParentProcessId = ' + $entry.ProcessId }
            }
            # Windows console creation was observed during the real PS5.1
            # preparation check. Permit only its verified System32 conhost;
            # game/application children, a second host and host children fail.
            $descendants = @(Get-CimInstance Win32_Process -Filter $parentFilter -OperationTimeoutSec 2 |
                Where-Object { $_.CreationDate.ToUniversalTime().Ticks -ge $createdTicks })
            $record.PeakProcessCount = [Math]::Max($record.PeakProcessCount,1+$descendants.Count)
            foreach ($descendant in $descendants) {
                $descendantTicks = [string]$descendant.CreationDate.ToUniversalTime().Ticks
                $identityRecords = @($record.Descendants | Where-Object { $_.ProcessId -eq $descendant.ProcessId -and $_.CreatedUtcTicks -ceq $descendantTicks })
                if ($identityRecords.Count -eq 0) {
                    $childRecord = [ordered]@{ProcessId=[int]$descendant.ProcessId;ParentProcessId=[int]$descendant.ParentProcessId;
                        Name=[string]$descendant.Name;ExecutablePath=[string]$descendant.ExecutablePath;
                        CreationDate=$descendant.CreationDate.ToUniversalTime().ToString('O');CreatedUtcTicks=$descendantTicks;
                        ObservedElapsedSeconds=$operationClock.Elapsed.TotalSeconds;IdentityVerified=$false;Role='Unapproved';
                        HandleCreatedUtcTicks='';Exited=$false;ExitCode=$null;TerminatedAfterDrainTimeout=$false;
                        PeakWorkingSetBytes=0L;PeakPrivateBytes=0L;Samples=0}
                    $record.Descendants += $childRecord
                } else { $childRecord = $identityRecords[0] }
                $allowedConsole = $descendant.ParentProcessId -eq $processId -and $descendant.Name -ieq 'conhost.exe' -and
                    $descendant.CreationDate.ToUniversalTime().Ticks -ge $createdTicks -and
                    [string]::Equals([string]$descendant.ExecutablePath,$consoleHostPath,[StringComparison]::OrdinalIgnoreCase)
                if (!$allowedConsole) {
                    throw ('A check-only fixture created an unapproved child: '+$descendant.Name+' PID='+$descendant.ProcessId+' path='+$descendant.ExecutablePath)
                }
                if (!$childRecord.IdentityVerified) {
                    Assert-TestCondition ($consoleHostEntries.Count -eq 0) 'A check-only fixture created a third process or a second console host.'
                    $consoleHostProcess = [Diagnostics.Process]::GetProcessById([int]$descendant.ProcessId)
                    $retained = $false
                    try {
                        [void]$consoleHostProcess.Handle
                        $hostCreatedTicks = $consoleHostProcess.StartTime.ToUniversalTime().Ticks
                        # CIM reports creation at microsecond precision, while
                        # the retained Windows handle exposes 100-ns ticks.
                        $cimDifference = $hostCreatedTicks - [long]$descendantTicks
                        Assert-TestCondition ($hostCreatedTicks -ge $createdTicks -and $cimDifference -ge 0 -and $cimDifference -lt 10 -and
                            (Test-OwnedFixtureProcessIdentity $consoleHostProcess ([int]$descendant.ProcessId) $hostCreatedTicks $consoleHostPath)) 'Windows console host identity differs from the observed child.'
                        $childRecord.IdentityVerified = $true
                        $childRecord.Role = 'WindowsConsoleHost'
                        $childRecord.HandleCreatedUtcTicks = [string]$hostCreatedTicks
                        $consoleHostEntries.Add([pscustomobject]@{Process=$consoleHostProcess;ProcessId=[int]$descendant.ProcessId;
                            CreatedUtcTicks=$hostCreatedTicks;ExecutablePath=$consoleHostPath;Record=$childRecord})
                        $retained = $true
                    } finally { if (!$retained) { $consoleHostProcess.Dispose() } }
                }
            }
            foreach ($entry in $consoleHostEntries) {
                if (Test-OwnedFixtureProcessIdentity $entry.Process $entry.ProcessId $entry.CreatedUtcTicks $entry.ExecutablePath) {
                    $entry.Record.Samples++
                    $entry.Record.PeakWorkingSetBytes = [Math]::Max($entry.Record.PeakWorkingSetBytes,$entry.Process.WorkingSet64)
                    $entry.Record.PeakPrivateBytes = [Math]::Max($entry.Record.PeakPrivateBytes,$entry.Process.PrivateMemorySize64)
                    $treeWorkingSet += $entry.Process.WorkingSet64
                    $treePrivateBytes += $entry.Process.PrivateMemorySize64
                    $treeProcessCount++
                } else { $entry.Record.Exited = $true }
            }
            $record.PeakWorkingSetBytes = [Math]::Max($record.PeakWorkingSetBytes,$treeWorkingSet)
            $record.PeakPrivateBytes = [Math]::Max($record.PeakPrivateBytes,$treePrivateBytes)
            $record.PeakProcessCount = [Math]::Max($record.PeakProcessCount,$treeProcessCount)
            $driver = [Diagnostics.Process]::GetCurrentProcess()
            try {
                $record.PeakDriverWorkingSetBytes = [Math]::Max($record.PeakDriverWorkingSetBytes,$driver.WorkingSet64)
                $record.PeakDriverPrivateBytes = [Math]::Max($record.PeakDriverPrivateBytes,$driver.PrivateMemorySize64)
            } finally { $driver.Dispose() }
            Assert-TestCondition ($record.PeakWorkingSetBytes -le 512MB -and $record.PeakPrivateBytes -le 512MB) 'The owned fixture tree exceeded its 512 MiB memory budget.'
            if ($operationClock.ElapsedMilliseconds -ge $timeoutMilliseconds) { throw ('Owned test process timed out: ' + $Name) }
            Assert-TestDeadline
            [void]$process.WaitForExit(200)
        }
        $process.WaitForExit()
        $record.ExitCode = $process.ExitCode
        $record.Exited = $true
        Wait-TestConsoleHosts $consoleHostEntries
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        Assert-TestCondition (($stdout.Length+$stderr.Length) -le 65536) 'Fixture process output exceeded the 64 KiB budget.'
        return [pscustomobject]@{ExitCode=$process.ExitCode;Stdout=$stdout;Stderr=$stderr}
    } finally {
        try {
            if (!$process.HasExited) {
                # Retain and verify the handle, complete executable path, PID and
                # creation time before stopping this one owned fixture process.
                Assert-TestCondition ($process.Id -eq $processId -and $process.StartTime.ToUniversalTime().Ticks -eq $createdTicks -and
                    [string]::Equals($process.MainModule.FileName,$executablePath,[StringComparison]::OrdinalIgnoreCase)) 'Refusing to stop an unverifiable fixture process.'
                $process.Kill()
                Assert-TestCondition ($process.WaitForExit(5000)) 'The owned fixture process did not exit after cancellation.'
            }
        } finally {
            try {
                Wait-TestConsoleHosts $consoleHostEntries -Cancellation
            } finally {
                # Preserve output evidence even when sampling, identity verification
                # or a budget assertion fails. A retained pipe has a bounded wait.
                foreach ($stream in @(
                @{Name='stdout';Task=$stdoutTask;Value=$stdout;Path=$record.StdoutPath},
                @{Name='stderr';Task=$stderrTask;Value=$stderr;Path=$record.StderrPath})) {
                $captured = $stream.Value
                try {
                    if ($null -eq $captured) {
                        if (!$stream.Task.Wait(2000)) { throw ($stream.Name+' did not reach end-of-stream within 2 seconds.') }
                        $captured = $stream.Task.GetAwaiter().GetResult()
                    }
                    if ($captured.Length -gt 32768) {
                        $captured = $captured.Substring(0,32768)
                        $record.OutputTruncated = $true
                    }
                } catch {
                    $record.OutputCaptureErrors += $_.Exception.Message
                    if ($null -eq $captured) { $captured = 'Output capture incomplete: '+$_.Exception.Message }
                }
                [IO.File]::WriteAllText($stream.Path,[string]$captured,$utf8)
            }
                $record.Exited = $process.HasExited
                if ($record.Exited) { $record.ExitCode = $process.ExitCode }
                $record.ElapsedSeconds = $operationClock.Elapsed.TotalSeconds
                $processRuns.Add($record)
                foreach ($entry in $consoleHostEntries) { $entry.Process.Dispose() }
                $process.Dispose()
            }
        }
    }
}

try {
    Assert-TestNoReparse $Root
    Assert-TestNoReparse $PackagePath
    Assert-TestNoReparse $WorkRoot
    Assert-TestCondition ([IO.File]::Exists($windowsPowerShell)) 'Windows PowerShell 5.1 was not found.'
    $manifestPath = Join-Path $PackagePath 'manifest.json'
    Assert-TestCondition ([IO.File]::Exists($manifestPath)) 'PackagePath must point at an existing unified-build candidate containing manifest.json.'
    $manifest = [IO.File]::ReadAllText($manifestPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-TestCondition ($manifest.Schema -eq 1 -and $manifest.Kind -ceq 'DNF100ClientTools' -and [string]$manifest.BuildId -cmatch '^[a-f0-9]{32}$') 'The candidate manifest is invalid.'
    $packageFiles = @(Get-ChildItem -LiteralPath $PackagePath -File -Recurse)
    $packageBytes = [long](($packageFiles | Measure-Object Length -Sum).Sum)
    Assert-TestCondition ($packageBytes -le 8MB) 'The candidate leaves insufficient room within this check''s 10 MiB output budget.'
    foreach ($relative in @('ClientTools/Resource-Launcher.ps1','ClientTools/Start-Client.ps1','Tool/Client-Selection.ps1',
        'ClientTools/Launcher/DNF100Launcher.csproj','ClientTools/ResourceCompatibility/DNF100ResourceLauncher.csproj')) {
        $sourceHashes.Add([ordered]@{Path=$relative;SHA256=(Get-FileHash -LiteralPath (Join-Path $Root $relative) -Algorithm SHA256).Hash})
    }
    Assert-TestCondition (!(Test-Path -LiteralPath $runDirectory)) 'The unique fixture output already exists.'
    [void][IO.Directory]::CreateDirectory($client)
    [void][IO.Directory]::CreateDirectory((Join-Path $isolatedRoot 'Tool'))
    [void][IO.Directory]::CreateDirectory((Join-Path $isolatedRoot 'ClientTools'))
    [void][IO.Directory]::CreateDirectory((Join-Path $isolatedRoot 'Server/config'))
    foreach ($name in @('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')) {
        [IO.File]::WriteAllText((Join-Path $client $name),'Synthetic placeholder; never execute or use as a real game resource.',$utf8)
    }
    foreach ($name in @('ImagePacks2','Music','SoundPacks')) { [void][IO.Directory]::CreateDirectory((Join-Path $client $name)) }
    foreach ($relative in @('ClientTools/Resource-Launcher.ps1','Tool/Client-Selection.ps1','Server/config/local.example.json')) {
        [IO.File]::Copy((Join-Path $Root $relative),(Join-Path $isolatedRoot $relative),$false)
    }
    foreach ($name in @('Start-Client.ps1','Resource-Launcher.ps1','client-launch.example.json')) {
        [IO.File]::Copy((Join-Path $Root ('ClientTools/'+$name)),(Join-Path $client $name),$false)
    }
    $fixturePackage = Join-Path $client ('LocalTools/SourceBuilds/'+$manifest.BuildId)
    $fixturePackageBoundary = [IO.Path]::GetFullPath($fixturePackage).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    foreach ($file in $packageFiles) {
        Assert-TestDeadline
        Assert-TestNoReparse $file.FullName
        $relative = $file.FullName.Substring($PackagePath.Length+1)
        $destination = [IO.Path]::GetFullPath((Join-Path $fixturePackage $relative))
        Assert-TestCondition ($destination.StartsWith($fixturePackageBoundary,[StringComparison]::OrdinalIgnoreCase)) 'A copied candidate file escaped the synthetic package.'
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
        [IO.File]::Copy($file.FullName,$destination,$false)
    }
    $pointer = Join-Path $client 'LocalTools/source-tools.local.json'
    Write-TestJson $pointer ([ordered]@{Schema=1;BuildId=$manifest.BuildId})
    $pointerBytes = [IO.File]::ReadAllBytes($pointer)
    $fixtureManifest = Join-Path $fixturePackage 'manifest.json'
    $manifestBytes = [IO.File]::ReadAllBytes($fixtureManifest)
    $resourceDll = Join-Path $fixturePackage 'ResourceCompatibility/DNF100ResourceLauncher.dll'
    $fixtureLauncher = Join-Path $fixturePackage 'Launcher/DNF100Launcher.exe'
    $inputHashes = @(
        [ordered]@{Path='manifest.json';SHA256=(Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash},
        [ordered]@{Path='Launcher/DNF100Launcher.exe';SHA256=(Get-FileHash -LiteralPath $fixtureLauncher -Algorithm SHA256).Hash},
        [ordered]@{Path='ResourceCompatibility/DNF100ResourceLauncher.dll';SHA256=(Get-FileHash -LiteralPath $resourceDll -Algorithm SHA256).Hash}
    )
    . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
    . (Join-Path $Root 'Tool/Client-Selection.ps1')
    $bridge = Join-Path $client 'client-start'

    Invoke-TestStep 'source-package-paired-selection' {
        $selected = Get-ClientSourceBuildPackage -ClientRoot $client
        Assert-TestCondition ([string]::Equals($selected.Launcher,$fixtureLauncher,[StringComparison]::OrdinalIgnoreCase)) 'The source pointer did not select its launcher.'
        Assert-TestCondition (Test-ClientDelegateLauncher -ClientRoot $client -Launcher $fixtureLauncher) 'The selected source launcher was rejected.'
        $resourceSelection = Get-ClientResourceLauncher -ClientRoot $client -DelegateLauncher $fixtureLauncher -Project $bridge
        Assert-TestCondition ([string]::Equals($resourceSelection.Path,(Join-Path $fixturePackage 'ResourceCompatibility/DNF100ResourceLauncher.exe'),[StringComparison]::OrdinalIgnoreCase)) 'The paired resource tool was not selected.'
    }
    Invoke-TestStep 'windows-powershell-prepare-only' {
        $prepared = Invoke-TestProcess 'prepare-only' $windowsPowerShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $client 'Start-Client.ps1'),'-ClientRoot',$client,'-PrepareOnly')
        Assert-TestCondition ($prepared.ExitCode -eq 0) ('PrepareOnly failed: ' + $prepared.Stderr)
        $outcome = $prepared.Stdout.Trim().Split([char]10)[-1] | ConvertFrom-Json
        Assert-TestCondition ($outcome.Outcome -eq 'ClientBridgePreparedOnly' -and !$outcome.ClientStarted -and !$outcome.ServerStarted -and !$outcome.ServerFilesRead) 'PrepareOnly did not report a client-only preparation.'
        Assert-TestCondition ([IO.File]::Exists((Join-Path $bridge 'runtime/config/instance.json'))) 'PrepareOnly did not write its synthetic bridge configuration.'
        $instance = [IO.File]::ReadAllText((Join-Path $bridge 'runtime/config/instance.json')) | ConvertFrom-Json
        Assert-TestCondition ($instance.client.localGmCommands -eq $false) 'The client-only GM bridge must default to disabled.'
        Assert-TestCondition ($instance.client.nativePartyNotices -is [bool] -and $instance.client.nativePartyNotices) 'The standalone bridge must request the complete native N9 profile.'
    }
    Invoke-TestStep 'standalone-native-server-receipt' {
        # Synthetic process metadata exercises the production argument/file
        # validator; this step does not claim a live listener or start Host.
        $serverRoot=Join-Path $fixture 'server root with spaces'
        $null=[IO.Directory]::CreateDirectory((Join-Path $serverRoot 'runtime'))
        $serverHost=Join-Path $serverRoot 'Serve100.Host.dll'
        [IO.File]::WriteAllText($serverHost,'synthetic host identity',$utf8)
        $image=Join-Path $serverRoot 'dotnet.exe'
        $snapshot=[pscustomobject]@{ProcessId=17;ExecutablePath=$image;CommandLine=('"'+$image+'" "'+$serverHost+'" --root "'+$serverRoot+'"')}
        $readyPath=Join-Path $serverRoot 'runtime/next-ready.json'
        $valid=[ordered]@{Schema=1;ProcessId=17;StartedUtcTicks=123456789;LocalEntry=$true;NativePartyNotices=$true;
            ChannelPort=7001;GamePort=10019;HostPath=$serverHost;HostSha256=(Get-FileHash -LiteralPath $serverHost -Algorithm SHA256).Hash}
        Write-TestJson $readyPath $valid
        $resolved=Resolve-ClientNativeServerReady -Process $snapshot -StartedUtcTicks 123456789
        Assert-TestCondition ($resolved.Path -eq $readyPath -and $resolved.ProcessId -eq 17) 'The running Host root with spaces did not resolve to its receipt.'
        foreach($fault in @('pid','created','profile','port','hash','host','missing','oversize')){
            Write-TestJson $readyPath $valid
            $body=[IO.File]::ReadAllText($readyPath)|ConvertFrom-Json
            switch($fault){
                'pid'{$body.ProcessId=18}
                'created'{$body.StartedUtcTicks=123456788}
                'profile'{$body.NativePartyNotices=$false}
                'port'{$body.ChannelPort=7002}
                'hash'{$body.HostSha256=('0'*64)}
                'host'{$body.HostPath=Join-Path $serverRoot 'unrelated.dll'}
            }
            Write-TestJson $readyPath $body
            if($fault -eq 'missing'){[IO.File]::Delete($readyPath)}
            if($fault -eq 'oversize'){[IO.File]::WriteAllText($readyPath,(' '*65537),$utf8)}
            $rejected=$false
            try{Resolve-ClientNativeServerReady -Process $snapshot -StartedUtcTicks 123456789|Out-Null}catch{$rejected=$true}
            Assert-TestCondition $rejected ('An invalid standalone server receipt was accepted: '+$fault)
        }
        Write-TestJson $readyPath $valid
        $rejected=$false
        try{Resolve-ClientNativeServerReady -Process $snapshot -StartedUtcTicks 123456789 -ServerRoot (Join-Path $fixture 'other server')|Out-Null}catch{$rejected=$true}
        Assert-TestCondition $rejected 'A configured root unrelated to the listener was accepted.'
    }
    Invoke-TestStep 'standalone-listener-address-recheck' {
        # Only the OS observations are synthetic; exercise the complete
        # production listener lookup and actual Host/receipt file validation.
        $serverRoot=Join-Path $fixture 'server root with spaces'
        $image=Join-Path $serverRoot 'dotnet.exe'
        $snapshot=[pscustomobject]@{ProcessId=17;ExecutablePath=$image;CommandLine=('"'+$image+'" "'+(Join-Path $serverRoot 'Serve100.Host.dll')+'" --root "'+$serverRoot+'"')}
        $observed=[pscustomobject]@{Path=$image;StartTime=[DateTime]::new(123456789,[DateTimeKind]::Utc);HasExited=$false}
        $observed | Add-Member -MemberType ScriptMethod -Name Refresh -Value {}
        function Get-NetTCPConnection {
            [CmdletBinding()]param([string]$State,[int]$LocalPort)
            Assert-TestCondition ($State -eq 'Listen' -and $LocalPort -eq 7001) 'The readiness check queried an unrelated endpoint.'
            $observations.Reads++
            if($observations.Reads -eq 1){$observations.First}else{$observations.Second}
        }
        function Get-CimInstance {
            [CmdletBinding()]param([string]$ClassName,[string]$Filter)
            Assert-TestCondition ($ClassName -eq 'Win32_Process' -and $Filter -eq 'ProcessId=17') 'An unrelated listener process was inspected.'
            return $snapshot
        }
        function Get-Process {
            [CmdletBinding()]param([int]$Id)
            Assert-TestCondition ($Id -eq 17) 'An unrelated process identity was opened.'
            return $observed
        }
        $local=[pscustomobject]@{LocalAddress='127.0.0.1';OwningProcess=17}
        $lan=[pscustomobject]@{LocalAddress='192.0.2.10';OwningProcess=23}
        $replacement=[pscustomobject]@{LocalAddress='127.0.0.1';OwningProcess=18}
        $otherLocal=[pscustomobject]@{LocalAddress='::1';OwningProcess=18}
        $cases=@(
            @{Name='unrelated-address-present';First=@($local,$lan);Second=@($local,$lan);Accept=$true},
            @{Name='unrelated-address-appeared';First=@($local);Second=@($local,$lan);Accept=$true},
            @{Name='local-owner-replaced';First=@($local);Second=@($replacement,$lan);Accept=$false},
            @{Name='local-listener-removed';First=@($local);Second=@($lan);Accept=$false},
            @{Name='local-owner-ambiguous';First=@($local);Second=@($local,$otherLocal,$lan);Accept=$false}
        )
        foreach($case in $cases){
            $observations=[pscustomobject]@{Reads=0;First=$case.First;Second=$case.Second}
            $result=$null;$failureMessage=''
            try{$result=Get-ClientNativeServerReady}catch{$failureMessage=$_.Exception.Message}
            Assert-TestCondition ($observations.Reads -eq 2) ('Both listener observations must run: '+$case.Name+' '+$failureMessage)
            if($case.Accept){
                Assert-TestCondition (!$failureMessage -and $result.ProcessId -eq 17 -and $result.Path -eq (Join-Path $serverRoot 'runtime/next-ready.json')) ('An unrelated address blocked the unchanged local server: '+$case.Name+' '+$failureMessage)
            }else{
                Assert-TestCondition ($failureMessage -eq 'The local server changed during client readiness verification.') ('A changed local listener was not rejected: '+$case.Name+' '+$failureMessage)
            }
        }
    }
    Invoke-TestStep 'windows-powershell-explicit-gm-bridge' {
        $localPath = Join-Path $client 'client-launch.local.json'
        $original = [IO.File]::ReadAllBytes($localPath)
        try {
            $local = [Text.Encoding]::UTF8.GetString($original) | ConvertFrom-Json
            $local.LocalGmCommands = $true
            Write-TestJson $localPath $local
            $enabled = Invoke-TestProcess 'prepare-gm' $windowsPowerShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $client 'Start-Client.ps1'),'-ClientRoot',$client,'-PrepareOnly')
            Assert-TestCondition ($enabled.ExitCode -eq 0) ('Explicit GM PrepareOnly failed: ' + $enabled.Stderr)
            $instance = [IO.File]::ReadAllText((Join-Path $bridge 'runtime/config/instance.json')) | ConvertFrom-Json
            Assert-TestCondition ($instance.client.localGmCommands -eq $true) 'The explicit GM flag was lost before launcher configuration.'
            $local.LocalGmCommands = 'false'
            Write-TestJson $localPath $local
            $invalid = Invoke-TestProcess 'prepare-invalid-gm' $windowsPowerShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $client 'Start-Client.ps1'),'-ClientRoot',$client,'-PrepareOnly')
            Assert-TestCondition ($invalid.ExitCode -ne 0 -and ($invalid.Stderr+$invalid.Stdout).Contains('LocalGmCommands must be a JSON boolean')) 'A string must not be treated as an enabled GM flag.'
        } finally { [IO.File]::WriteAllBytes($localPath,$original) }
    }
    Invoke-TestStep 'repository-noninteractive-source-selection' {
        $configured = Get-StartupClientConfig -Root $isolatedRoot -ClientDirectory $client -NonInteractive
        Assert-TestCondition ([string]::Equals($configured.Launcher,$fixtureLauncher,[StringComparison]::OrdinalIgnoreCase)) 'Repository selection did not use the paired source launcher.'
        $saved = [IO.File]::ReadAllText((Join-Path $isolatedRoot 'Server/config/local.json')) | ConvertFrom-Json
        Assert-TestCondition ([string]::Equals($saved.Gameplay.ClientDirectory,$client,[StringComparison]::OrdinalIgnoreCase) -and
            [string]::Equals($saved.Gameplay.Launcher,$fixtureLauncher,[StringComparison]::OrdinalIgnoreCase)) 'Repository selection saved mismatched paths.'
    }
    Invoke-TestStep 'modified-resource-dll-rejected' {
        $originalDll = [IO.File]::ReadAllBytes($resourceDll)
        try {
            [IO.File]::WriteAllText($resourceDll,'Synthetic corruption',$utf8)
            Assert-TestRejected { Get-ClientSourceBuildPackage -ClientRoot $client } 'Modified resource DLL'
        } finally { [IO.File]::WriteAllBytes($resourceDll,$originalDll) }
    }
    Invoke-TestStep 'missing-resource-file-rejected' {
        $backup = Join-Path $fixture 'missing-resource.dll'
        [IO.File]::Move($resourceDll,$backup)
        try { Assert-TestRejected { Get-ClientSourceBuildPackage -ClientRoot $client } 'Missing resource DLL' }
        finally { [IO.File]::Move($backup,$resourceDll) }
    }
    Invoke-TestStep 'manifest-path-traversal-rejected' {
        $invalidManifest = [Text.Encoding]::UTF8.GetString($manifestBytes) | ConvertFrom-Json
        $invalidManifest.Files[0].Path = '../../outside.exe'
        try {
            Write-TestJson $fixtureManifest $invalidManifest
            Assert-TestRejected { Get-ClientSourceBuildPackage -ClientRoot $client } 'Manifest path traversal'
        } finally { [IO.File]::WriteAllBytes($fixtureManifest,$manifestBytes) }
    }
    Invoke-TestStep 'mixed-delegate-rejected' {
        $otherLauncher = Join-Path $client 'LocalTools/other-launcher.exe'
        [IO.File]::Copy($fixtureLauncher,$otherLauncher,$false)
        try { Assert-TestRejected { Get-ClientResourceLauncher -ClientRoot $client -DelegateLauncher $otherLauncher -Project $bridge } 'Mixed delegate launcher' }
        finally { [IO.File]::Delete($otherLauncher) }
    }
    Invoke-TestStep 'malformed-pointer-rejected' {
        try {
            Write-TestJson $pointer ([ordered]@{Schema=1;BuildId='../../outside'})
            Assert-TestRejected { Get-ClientSourceBuildPackage -ClientRoot $client } 'Malformed source pointer'
        } finally { [IO.File]::WriteAllBytes($pointer,$pointerBytes) }
    }
    Invoke-TestStep 'missing-pointer-preserves-legacy-selection' {
        $backupPointer = Join-Path $fixture 'saved-source-pointer.json'
        [IO.File]::Move($pointer,$backupPointer)
        try {
            Assert-TestCondition ($null -eq (Get-ClientSourceBuildPackage -ClientRoot $client)) 'An absent pointer did not return null.'
            $legacyPath = Join-Path $client 'LocalTools/ResourceCompatibility/sound-v1/DNF100ResourceLauncher.exe'
            Assert-TestCondition ([string]::Equals((Get-ClientResourceLauncherPath -ClientRoot $client),$legacyPath,[StringComparison]::OrdinalIgnoreCase)) 'An absent pointer did not preserve the legacy resource location.'
        } finally { [IO.File]::Move($backupPointer,$pointer) }
    }
    Invoke-TestStep 'compiled-delegate-pin-check-only' {
        $resourceExe = Join-Path $fixturePackage 'ResourceCompatibility/DNF100ResourceLauncher.exe'
        $checked = Invoke-TestProcess 'resource-check-only' $resourceExe @('--client-dir',$client,'--delegate-launcher',$fixtureLauncher,'--project',$bridge,'--check-only')
        Assert-TestCondition ($checked.ExitCode -ne 0) 'The synthetic client unexpectedly passed real client pin validation.'
        $pinLog = [IO.File]::ReadAllText((Join-Path $bridge 'runtime/logs/texture-path-latest.log'),[Text.Encoding]::UTF8)
        $firstPin = [regex]::Match($pinLog,'(?m)^.* PIN_OK .* sha256=([A-F0-9]{64}) path=(.*)$')
        Assert-TestCondition ($firstPin.Success -and $firstPin.Groups[1].Value -ceq $manifest.DelegateLauncherSHA256 -and
            [string]::Equals($firstPin.Groups[2].Value.Trim(),$fixtureLauncher,[StringComparison]::OrdinalIgnoreCase)) 'Check-only did not first accept the actual compiled delegate pin.'
        Assert-TestCondition ($pinLog.Contains('DNF.exe SHA256') -and $checked.Stderr.Contains('DNF.exe SHA256')) 'Check-only did not reject the placeholder game by SHA256.'
        Assert-TestCondition (!$pinLog.Contains('RESOURCE_STARTUP_READY') -and !$pinLog.Contains('Launched bootstrap')) 'Check-only unexpectedly reported client startup.'
    }
    Assert-TestCondition ((Get-FileHash -LiteralPath $fixtureManifest -Algorithm SHA256).Hash -ceq $inputHashes[0].SHA256 -and
        (Get-FileHash -LiteralPath $resourceDll -Algorithm SHA256).Hash -ceq $inputHashes[2].SHA256) 'The test did not restore the copied package.'
    Assert-TestCondition ([Convert]::ToBase64String([IO.File]::ReadAllBytes($pointer)) -ceq [Convert]::ToBase64String($pointerBytes)) 'The test did not preserve the original source pointer.'
    foreach ($source in $sourceHashes) {
        Assert-TestCondition ((Get-FileHash -LiteralPath (Join-Path $Root $source.Path) -Algorithm SHA256).Hash -ceq $source.SHA256) 'Client tools source changed during integration checks.'
    }
    $maximumFixtureBytes = [long]((Get-ChildItem -LiteralPath $runDirectory -File -Recurse | Measure-Object Length -Sum).Sum)
    Assert-TestCondition ($maximumFixtureBytes -lt 10MB) 'The integration check exceeded its 10 MiB storage budget.'
    Assert-TestCondition (@($processRuns | Where-Object { !$_.Exited }).Count -eq 0) 'A fixture process still owns the synthetic files.'
    Assert-TestCondition (@($processRuns | ForEach-Object { $_.Descendants } | Where-Object { $_.Role -eq 'WindowsConsoleHost' -and !$_.Exited }).Count -eq 0) 'An owned Windows console host still owns the synthetic files.'
    Assert-TestDeadline
    $resolvedFixture = [IO.Path]::GetFullPath($fixture).TrimEnd('\','/')
    $runBoundary = [IO.Path]::GetFullPath($runDirectory).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    Assert-TestCondition ($resolvedFixture.StartsWith($runBoundary,[StringComparison]::OrdinalIgnoreCase) -and
        [string]::Equals($resolvedFixture,(Join-Path $runDirectory 'fixture'),[StringComparison]::OrdinalIgnoreCase)) 'Refusing to delete a fixture outside this unique run.'
    Assert-TestNoReparse $fixture
    Remove-Item -LiteralPath $resolvedFixture -Recurse -Force
    $cleanupCompleted = $true
} catch {
    $failure = $_.Exception.Message
    [Console]::Error.WriteLine($failure)
} finally {
    if ([IO.Directory]::Exists($runDirectory)) {
        $report = [ordered]@{Schema=1;RunId=$runId;Outcome=$(if($failure){'Failed'}else{'Passed'});
            PackagePath=$PackagePath;BuildId=$(if($manifest){$manifest.BuildId}else{''});SourceDigest=$(if($manifest){$manifest.SourceDigest}else{''});
            TestDriverSHA256=$testDriverSHA256;SourceFiles=@($sourceHashes);PackageInputs=$inputHashes;Checks=@($checks);Processes=@($processRuns);
            ElapsedSeconds=$clock.Elapsed.TotalSeconds;PeakFixtureBytes=$maximumFixtureBytes;FixtureRemoved=$cleanupCompleted;
            Budget=@{TotalSeconds=180;OperationSeconds=60;OwnedProcessCount=$null;OwnedWorkingSetMiB=512;OwnedPrivateMiB=512;HostDrainSeconds=5;StorageMiB=10};
            ClientUI='NOT_OBSERVED';Failure=$failure}
        Write-TestJson (Join-Path $runDirectory 'test-result.json') $report
        Write-Host ('Client tools check report: ' + (Join-Path $runDirectory 'test-result.json'))
    }
}
if ($failure) { exit 1 }
exit 0
