[CmdletBinding()]
param([string]$Root='', [Parameter(Mandatory=$true)][string]$PackagePath)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root)
$PackagePath=[IO.Path]::GetFullPath($PackagePath)
. (Join-Path $Root 'Tool/Client-Selection.ps1')
$utf8=[Text.UTF8Encoding]::new($false)
$run=Join-Path $Root ('Work/StartupPreparationTests/'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$clock=[Diagnostics.Stopwatch]::StartNew()
$checks=[Collections.Generic.List[object]]::new()
$manifest=[IO.File]::ReadAllText((Join-Path $PackagePath 'manifest.json'))|ConvertFrom-Json
$script:buildCalls=0
$script:pickerNames=[Collections.Generic.List[string]]::new()
$script:choices=[Collections.Generic.Queue[string]]::new()
$script:failBuild=$false
$savedPvf=[Environment]::GetEnvironmentVariable('SERVE100_NEXT_Resources__Pvf')
[Environment]::SetEnvironmentVariable('SERVE100_NEXT_Resources__Pvf',$null)
function Assert([bool]$Condition,[string]$Reason){if(!$Condition){throw $Reason}}
function Json([string]$Path,$Value){[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth 10),$utf8)}
function Install-Pair([string]$Client){
    $package=Join-Path $Client ('LocalTools/SourceBuilds/'+$manifest.BuildId)
    [void][IO.Directory]::CreateDirectory($package)
    foreach($file in Get-ChildItem -LiteralPath $PackagePath -File -Recurse){
        $target=Join-Path $package $file.FullName.Substring($PackagePath.Length+1)
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($file.FullName,$target,$true)
    }
    Json (Join-Path $Client 'LocalTools/source-tools.local.json') @{Schema=1;BuildId=$manifest.BuildId}
}
# Only the picker and expensive build are substituted. Production path, package,
# hash, copy and configuration routines run against isolated synthetic inputs.
function Select-StartupFile([string]$Title,[string]$Name,[string]$InitialDirectory){
    $script:pickerNames.Add($Name)
    if(!$script:choices.Count){throw [OperationCanceledException]::new('Synthetic picker cancellation')}
    return $script:choices.Dequeue()
}
function Invoke-StartupClientToolsBuild([string]$Root,[string]$Client){
    $script:buildCalls++
    if($script:failBuild){throw 'Synthetic build failure'}
    Install-Pair $Client
}
function Fixture([string]$Name,[switch]$Tools){
    $base=Join-Path $run $Name
    $repository=Join-Path $base 'repository'
    $client=Join-Path $base 'client with spaces'
    foreach($path in @($client,(Join-Path $repository 'Tool'),(Join-Path $repository 'ClientTools'),
        (Join-Path $repository 'Server/config'),(Join-Path $repository 'Server/Data/Pvf'))){[void][IO.Directory]::CreateDirectory($path)}
    foreach($relative in @('Tool/Runtime-Config.ps1','ClientTools/Resource-Launcher.ps1')){
        [IO.File]::Copy((Join-Path $Root $relative),(Join-Path $repository $relative))
    }
    foreach($name in @('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')){
        [IO.File]::WriteAllText((Join-Path $client $name),('Synthetic non-executable input: '+$name),$utf8)
    }
    $pvf=Join-Path $client 'Script.pvf'
    Json (Join-Path $repository 'Server/Data/resource-manifest.json') @{Schema=1;Files=@(@{Path='Pvf/Script.pvf';Bytes=(Get-Item $pvf).Length;SHA256=(Get-FileHash $pvf).Hash;IncludedInGit=$false})}
    $config=@{Resources=@{Pvf='Data/Pvf/Script.pvf'};Gameplay=@{ClientDirectory=$client;Launcher='missing-launcher.exe'}}
    $local=Join-Path $repository 'Server/config/local.json'
    Json $local $config
    Json (Join-Path $repository 'Server/config/local.example.json') $config
    if($Tools){Install-Pair $client}
    return [pscustomobject]@{Root=$repository;Client=$client;Local=$local;Pvf=(Join-Path $repository 'Server/Data/Pvf/Script.pvf');Original=[IO.File]::ReadAllText($local)}
}
function Prepare($Fixture,[string]$Client='',[switch]$NonInteractive,[switch]$Force){
    Get-StartupClientConfig -Root $Fixture.Root -ClientDirectory $Client -PrepareRuntimeInputs -NonInteractive:$NonInteractive -ForceClientToolsBuild:$Force
}
function Rejected([scriptblock]$Body){
    $errorSeen=$false
    try{& $Body|Out-Null}catch{$errorSeen=$true}
    Assert $errorSeen 'Invalid input unexpectedly accepted'
}
function Original-Config($Fixture){Assert ([IO.File]::ReadAllText($Fixture.Local) -ceq $Fixture.Original) 'Failure changed original configuration'}
function Check([string]$Name,[scriptblock]$Body){
    Assert ($clock.Elapsed.TotalSeconds -lt 180) 'Startup checks exceeded 180 seconds'
    $script:buildCalls=0;$script:pickerNames.Clear();$script:choices.Clear();$script:failBuild=$false
    try{& $Body;$checks.Add(@{Name=$Name;Outcome='Passed'});Write-Host ('PASS '+$Name)}
    catch{$checks.Add(@{Name=$Name;Outcome='Failed';Error=$_.Exception.Message});throw}
}
$failure=$null
try{
    Check 'first interactive BuildRun selects client even with a valid example path then reuses saved choice' {
        $f=Fixture 'first-interactive';[IO.File]::Delete($f.Local)
        $script:choices.Enqueue((Join-Path $f.Client 'DNF.exe'))
        $result=Prepare $f -Force
        Assert ($result.Client -ceq $f.Client -and ($script:pickerNames -join ',') -ceq 'DNF.exe' -and $script:buildCalls -eq 1) 'First BuildRun did not explicitly select the client'
        $script:pickerNames.Clear();$null=Prepare $f -Force
        Assert ($script:pickerNames.Count -eq 0 -and $script:buildCalls -eq 2) 'Saved choice was not reused on the next BuildRun'
    }
    Check 'first picker cancellation leaves missing config and runtime inputs untouched' {
        $f=Fixture 'first-cancel';[IO.File]::Delete($f.Local)
        Rejected {Prepare $f -Force}
        Assert ($script:pickerNames.Count -eq 1 -and $script:buildCalls -eq 0 -and ![IO.File]::Exists($f.Local) -and ![IO.File]::Exists($f.Pvf)) 'Cancelled first startup wrote configuration or prepared inputs'
    }
    Check 'fresh checkout saves first local config after preparing both inputs' {
        $f=Fixture 'fresh';[IO.File]::Delete($f.Local);$result=Prepare $f -NonInteractive
        Assert ($script:buildCalls -eq 1 -and [IO.File]::Exists($f.Pvf) -and [IO.File]::Exists($f.Local) -and [IO.File]::Exists($result.Launcher)) 'Fresh checkout did not prepare all inputs'
    }
    Check 'same directory PVF prepared, complete tools reused' {
        $f=Fixture 'first' -Tools;$result=Prepare $f -NonInteractive
        Assert ((Get-FileHash $f.Pvf).Hash -ceq (Get-FileHash (Join-Path $f.Client 'Script.pvf')).Hash) 'Same-directory PVF was not copied'
        Assert ($result.Client -ceq $f.Client -and $script:buildCalls -eq 0 -and $script:pickerNames.Count -eq 0) 'Unexpected build or picker'
        Assert ($result.Launcher.Contains($manifest.BuildId)) 'Wrong paired launcher saved'
        $modified=(Get-Item $f.Pvf).LastWriteTimeUtc
        $null=Prepare $f -NonInteractive
        Assert ((Get-Item $f.Pvf).LastWriteTimeUtc -eq $modified -and $script:buildCalls -eq 0) 'Repeat startup rewrote PVF or rebuilt tools'
    }
    Check 'missing tools repaired before PVF and configuration save' {
        $f=Fixture 'missing';$result=Prepare $f -NonInteractive
        Assert ($script:buildCalls -eq 1 -and [IO.File]::Exists($f.Pvf) -and [IO.File]::Exists($result.Launcher)) 'Missing-tool preparation failed'
    }
    Check 'damaged pair repaired and forced build invoked once' {
        $f=Fixture 'damaged' -Tools
        $dll=Join-Path $f.Client ('LocalTools/SourceBuilds/'+$manifest.BuildId+'/ResourceCompatibility/DNF100ResourceLauncher.dll')
        [IO.File]::AppendAllText($dll,'corrupted')
        $null=Prepare $f -NonInteractive
        Assert ($script:buildCalls -eq 1) 'Damaged tool was reused'
        $script:buildCalls=0;$null=Prepare $f -NonInteractive -Force
        Assert ($script:buildCalls -eq 1) 'BuildRun did not force one build'
    }
    Check 'invalid client selects DNF once and finds adjacent PVF' {
        $f=Fixture 'picker' -Tools;$script:choices.Enqueue((Join-Path $f.Client 'DNF.exe'))
        $result=Prepare $f -Client (Join-Path $run 'absent')
        Assert ($result.Client -ceq $f.Client -and ($script:pickerNames -join ',') -ceq 'DNF.exe') 'Picker asked for another file'
    }
    Check 'picker cancellation preserves configuration and does not build' {
        $f=Fixture 'cancel';Rejected {Prepare $f -Client (Join-Path $run 'absent')};Original-Config $f
        Assert ($script:buildCalls -eq 0 -and ![IO.File]::Exists($f.Pvf)) 'Cancellation prepared inputs'
    }
    Check 'missing adjacent PVF rejected without noninteractive picker' {
        $f=Fixture 'absent-pvf';[IO.File]::Delete((Join-Path $f.Client 'Script.pvf'))
        Rejected {Prepare $f -NonInteractive};Original-Config $f
        Assert ($script:buildCalls -eq 0 -and $script:pickerNames.Count -eq 0) 'Invalid noninteractive client invoked picker or build'
    }
    Check 'edited PVF copied without a manifest version restriction' {
        $f=Fixture 'edited';[IO.File]::AppendAllText((Join-Path $f.Client 'Script.pvf'),'local edit')
        $null=Prepare $f -NonInteractive
        Assert ($script:buildCalls -eq 1 -and $script:pickerNames.Count -eq 0) 'Edited PVF triggered client reselection'
        Assert ((Get-FileHash $f.Pvf).Hash -ceq (Get-FileHash (Join-Path $f.Client 'Script.pvf')).Hash) 'Edited PVF copy differs'
    }
    Check 'empty PVF reselects complete client instead of another PVF' {
        $f=Fixture 'reselect' -Tools;$bad=Join-Path $run 'wrong client'
        [void][IO.Directory]::CreateDirectory($bad)
        foreach($file in Get-ChildItem $f.Client -File){[IO.File]::Copy($file.FullName,(Join-Path $bad $file.Name))}
        [IO.File]::WriteAllBytes((Join-Path $bad 'Script.pvf'),[byte[]]@())
        $script:choices.Enqueue((Join-Path $f.Client 'DNF.exe'));$result=Prepare $f -Client $bad
        Assert ($result.Client -ceq $f.Client -and ($script:pickerNames -join ',') -ceq 'DNF.exe') 'Empty PVF did not reselect DNF'
    }
    Check 'tool build failure preserves configuration and PVF destination' {
        $f=Fixture 'build-failure';$script:failBuild=$true
        Rejected {Prepare $f -NonInteractive};Original-Config $f
        Assert ($script:buildCalls -eq 1 -and ![IO.File]::Exists($f.Pvf)) 'Failed build saved inputs'
    }
    Check 'existing server PVF never overwritten' {
        $f=Fixture 'existing' -Tools;[IO.File]::WriteAllText($f.Pvf,'Existing input left for normal resource precheck')
        $before=(Get-FileHash $f.Pvf).Hash;$null=Prepare $f -NonInteractive
        Assert ((Get-FileHash $f.Pvf).Hash -ceq $before) 'Existing PVF overwritten'
    }
    Check 'changed source copy refused and pending file removed' {
        $f=Fixture 'changed';$config=[IO.File]::ReadAllText($f.Local)|ConvertFrom-Json
        $plan=Get-StartupPvfPlan $f.Root $config $f.Client -NonInteractive
        [IO.File]::AppendAllText($plan.Source,'changed after validation');Rejected {Save-StartupPvf $plan}
        Assert (![IO.File]::Exists($f.Pvf) -and @(Get-ChildItem ([IO.Path]::GetDirectoryName($f.Pvf)) -Filter '.startup-*' -Force).Count -eq 0) 'Changed PVF or pending copy remained'
    }
    Check 'destination appearing during preparation preserved' {
        $f=Fixture 'race';$config=[IO.File]::ReadAllText($f.Local)|ConvertFrom-Json
        $plan=Get-StartupPvfPlan $f.Root $config $f.Client -NonInteractive
        [IO.File]::WriteAllText($f.Pvf,'Concurrent original');Rejected {Save-StartupPvf $plan}
        Assert ([IO.File]::ReadAllText($f.Pvf) -ceq 'Concurrent original') 'Concurrent destination overwritten'
    }
    Check 'resource precheck accepts changed PVF but rejects empty missing and changed bundled inputs' {
        $f=Fixture 'resource-check';$framework=Join-Path $f.Root 'Server'
        $rows=@()
        foreach($name in @('channel_info.etc','Pvf/Script.pvf','Pvf/sk.dat','Pvf/Client100Profile.json')) {
            $path=Join-Path $framework ('Data/'+$name);[IO.File]::WriteAllText($path,('Synthetic resource '+$name),$utf8)
            $rows+=@{Path=$name;Bytes=(Get-Item $path).Length;SHA256=(Get-FileHash $path).Hash;IncludedInGit=($name -ne 'Pvf/Script.pvf')}
        }
        Json (Join-Path $framework 'Data/resource-manifest.json') @{Schema=1;Files=$rows}
        Json $f.Local @{Resources=@{Pvf='Data/Pvf/Script.pvf';ClientProfile='Data/Pvf/Client100Profile.json'};Gameplay=@{ChannelScript='Data/channel_info.etc'}}
        $shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
        $checker=Join-Path $Root 'Tool/Check-Resources.ps1'
        function Check-ResourceExit([int]$Expected) {
            $process=Start-Process -FilePath $shell -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$checker+'"'),'-Root',('"'+$f.Root+'"')) -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput (Join-Path $f.Root 'stdout.txt') -RedirectStandardError (Join-Path $f.Root 'stderr.txt')
            Assert ($process.ExitCode -eq $Expected) ('Unexpected resource check exit: '+[IO.File]::ReadAllText((Join-Path $f.Root 'stderr.txt')))
        }
        Check-ResourceExit 0
        [IO.File]::WriteAllText($f.Pvf,('X'*(Get-Item $f.Pvf).Length),$utf8);Check-ResourceExit 0
        [IO.File]::AppendAllText($f.Pvf,'changed length');Check-ResourceExit 0
        [IO.File]::WriteAllBytes($f.Pvf,[byte[]]@());Check-ResourceExit 1
        [IO.File]::Delete($f.Pvf);Check-ResourceExit 1
        [IO.File]::WriteAllText($f.Pvf,'User editable PVF',$utf8)
        [IO.File]::AppendAllText((Join-Path $framework 'Data/Pvf/sk.dat'),'bad');Check-ResourceExit 1
    }
}catch{$failure=$_.Exception.Message;[Console]::Error.WriteLine($failure)}finally{
    [Environment]::SetEnvironmentVariable('SERVE100_NEXT_Resources__Pvf',$savedPvf)
    $source=@(foreach($path in @('Tool/Client-Selection.ps1','Tool/Test-StartupPreparation.ps1','ClientTools/Resource-Launcher.ps1','Tool/Runtime-Config.ps1')){
        @{Path=$path;SHA256=(Get-FileHash (Join-Path $Root $path)).Hash}
    })
    Json (Join-Path $run 'result.json') @{Outcome=$(if($failure){'Failed'}else{'Passed'});Checks=@($checks);ElapsedSeconds=$clock.Elapsed.TotalSeconds;
        Sources=$source;PackageBuildId=$manifest.BuildId;PackageSourceDigest=$manifest.SourceDigest;PackageFiles=$manifest.Files;
        Inputs='Synthetic, non-executable client and tiny PVF';Picker='Substituted';BuildRouting='Substituted; real build verified separately';
        Budget=@{TotalSeconds=180;Processes=1;WorkingSetMiB=512;StorageMiB=20};ClientUI='NOT_OBSERVED';Failure=$failure}
    Write-Host ('Startup preparation results: '+(Join-Path $run 'result.json'))
}
if($failure){exit 1}
