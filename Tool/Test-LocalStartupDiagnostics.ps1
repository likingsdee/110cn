[CmdletBinding()]
param([ValidateSet('All','Monitor','Console','Host')][string]$Case='All',[string]$HostDll='')
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -ne 5){throw 'Run this test with Windows PowerShell 5.1.'}
$Root=Split-Path -Parent $PSScriptRoot
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Local-Run.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors -join [Environment]::NewLine)}
foreach($name in @('Start-DiagnosticMonitor','Same-Path','Process-Identity','Match-Identity','Assert-LocalConsoleLogsAvailable','Get-DiagnosticSessionPath','Request-DiagnosticStop','Wait-DiagnosticStop','Get-DiagnosticProcessHandle','Get-ProvedServerHandle')){
    $node=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true)
    if($node){. ([scriptblock]::Create($node.Extent.Text))}
}
. (Join-Path $PSScriptRoot 'Build-LocalCandidate.ps1') -Root $Root
. (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
$work=Join-Path $Root ('Work/LocalStartupDiagnosticsTests/'+[guid]::NewGuid().ToString('N'))
$next=Join-Path $work 'Server';$runtime=Join-Path $next 'runtime'
[void][IO.Directory]::CreateDirectory($runtime)
$receiptFile=Join-Path $runtime 'local-run.json'
$shell=Join-Path $PSHOME 'powershell.exe'
$diagnosticDrainTimeoutMilliseconds=2500
$stdout=Join-Path $runtime 'local-server.stdout.log'
$stderr=Join-Path $runtime 'local-server.stderr.log'
$checks=0
function Assert-Fixture($Condition,[string]$Message){
    if(!$Condition){throw $Message}
    $script:checks++
}
function Assert-Failure([scriptblock]$Action,[string]$Pattern){
    $message=''
    try{& $Action}catch{$message=$_.Exception.Message}
    Assert-Fixture ($message -like $Pattern) ('Expected '+$Pattern+'; received: '+$message)
}
if($Case -in @('All','Monitor')){
    $worker=Join-Path $work 'monitor fixture.ps1'
    [IO.File]::WriteAllText($worker,@'
param([string]$StopMarker,[switch]$IgnoreStop,[int]$StopExitCode=0)
$deadline=[DateTime]::UtcNow.AddSeconds(30)
while([DateTime]::UtcNow -lt $deadline){
    if(!$IgnoreStop -and [IO.File]::Exists($StopMarker)){exit $StopExitCode}
    Start-Sleep -Milliseconds 25
}
exit 37
'@)
    # Use real child handles and control only which script runs and the CIM snapshot it returns.
    function Start-Process {
        param($FilePath,$ArgumentList,$WorkingDirectory,$WindowStyle,[switch]$PassThru)
        $script:spawnCommand=(ConvertTo-LocalCandidateArgument $FilePath)+' '+$ArgumentList
        $workerArgs=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(ConvertTo-LocalCandidateArgument $worker),'-StopMarker',(ConvertTo-LocalCandidateArgument $marker))
        if($scenario -eq 'stuck'){$workerArgs+='-IgnoreStop'}
        if($scenario -eq 'server handle'){$workerArgs+=@('-StopExitCode','37')}
        $script:child=Microsoft.PowerShell.Management\Start-Process -FilePath $FilePath -ArgumentList $workerArgs -WorkingDirectory $WorkingDirectory -WindowStyle $WindowStyle -PassThru:$PassThru
        [void]$script:child.Handle
        return [Diagnostics.Process]::GetProcessById($script:child.Id)
    }
    function Get-CimInstance {
        param($ClassName,$Filter,$OperationTimeoutSec)
        $script:polls++
        if($scenario -eq 'exit'){
            $script:child.Kill()
            [void]$script:child.WaitForExit(5000)
            return
        }
        if(($scenario -eq 'delay' -and $script:polls -lt 3) -or $scenario -eq 'visibility timeout'){return}
        $image=if($scenario -eq 'image mismatch'){Join-Path $work 'foreign.exe'}else{$shell}
        $line=if($scenario -eq 'command mismatch'){$script:spawnCommand+' -OtherRun'}else{$script:spawnCommand}
        [pscustomobject]@{ProcessId=$script:child.Id;ParentProcessId=$PID;ExecutablePath=$image;CommandLine=$line}
    }
    function Read-Json($Path){
        $ticks=$script:child.StartTime.ToUniversalTime().Ticks
        if($scenario -eq 'status mismatch'){$ticks++}
        $state=if($scenario -in @('failed status','stuck')){'Failed'}else{'Ready'}
        [pscustomobject]@{State=$state;RunId=$fixtureReceipt.RunId;ProcessId=$script:child.Id;ExecutablePath=$shell;StartedUtcTicks=$ticks}
    }
    function Save-Json($Path,$Value){[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth 5))}
    foreach($scenario in @('delay','exit','image mismatch','command mismatch','status mismatch','failed status','stuck','visibility timeout')){
        $script:polls=0;$script:child=$null
        $script:diagnosticStartupDrainIncomplete=$false
        $runId=[guid]::NewGuid().ToString('N')
        $sessionDir=Join-Path $runtime ('diagnostics/sessions/'+$runId)
        [void][IO.Directory]::CreateDirectory($sessionDir)
        $marker=Join-Path $sessionDir 'stop.request'
        $fixtureReceipt=[ordered]@{ProjectRoot=$Root;ServerRoot=$next;RunId=$runId;DiagnosticSessionFile=(Join-Path $sessionDir 'session.json');DiagnosticMonitor=$null}
        Save-Json $receiptFile $fixtureReceipt
        try{
            switch($scenario){
                'delay' {
                    Start-DiagnosticMonitor $fixtureReceipt
                    $saved=[IO.File]::ReadAllText($receiptFile)|ConvertFrom-Json
                    Assert-Fixture ($polls -ge 3 -and $saved.DiagnosticMonitor.StartedUtcTicks -eq $child.StartTime.ToUniversalTime().Ticks) 'Delayed CIM identity did not bind the original process.'
                }
                'exit' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*exited with code*before readiness*'}
                'image mismatch' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*executable path mismatch*'}
                'command mismatch' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*command line mismatch*'}
                'status mismatch' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*readiness identity mismatch*'}
                'failed status' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*reported failure before readiness*'}
                'stuck' {
                    Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*reported failure before readiness*drain timed out*'
                    $saved=[IO.File]::ReadAllText($receiptFile)|ConvertFrom-Json
                    Assert-Fixture ($diagnosticStartupDrainIncomplete -and !$child.HasExited -and [IO.File]::Exists($marker)) 'Timed out startup did not retain the live observer and stop marker.'
                    Assert-Fixture (!$saved.DiagnosticMonitor -and $saved.DiagnosticMonitorStartup.ProcessId -eq $child.Id -and $saved.DiagnosticMonitorStartup.StartedUtcTicks -eq $child.StartTime.ToUniversalTime().Ticks) 'Timed out startup lost the original launch identity from its receipt.'
                    Assert-Failure {Wait-DiagnosticStop $saved} '*drain timed out*'
                }
                'visibility timeout' {Assert-Failure {Start-DiagnosticMonitor $fixtureReceipt} '*readiness timed out (CIM has not reported*'}
            }
            if($scenario -in @('exit','image mismatch','command mismatch','visibility timeout')){
                Assert-Fixture (!$fixtureReceipt.DiagnosticMonitor) 'An unproved identity entered the receipt.'
            }
            if($scenario -in @('image mismatch','command mismatch','status mismatch','failed status','visibility timeout')){
                Assert-Fixture ($child.HasExited -and [IO.File]::Exists($marker) -and !$diagnosticStartupDrainIncomplete) 'Startup returned before its own observer acknowledged the stop marker.'
            }
        }finally{
            if($child){
                if(!$child.HasExited){$child.Kill();[void]$child.WaitForExit(5000)}
                $child.Dispose()
            }
        }
    }
    $scenario='server handle';$marker=Join-Path $work 'server.exit'
    $unbound=Start-Process -FilePath $shell -ArgumentList 'server fixture' -WorkingDirectory $work -WindowStyle Hidden -PassThru
    $verified=$null
    try{
        $serverIdentity=Process-Identity $unbound.Id
        $verified=Get-ProvedServerHandle $serverIdentity
        Assert-Fixture ($null -ne $verified) 'Server process identity could not be bound to a handle.'
        $unbound.Dispose();$child.Dispose();$script:child=$null
        [IO.File]::WriteAllText($marker,'exit')
        Assert-Fixture ($verified.WaitForExit(5000) -and $verified.ExitCode -eq 37) 'The retained server handle lost the actual exit code.'
    }finally{
        $unbound.Dispose()
        if($verified){if(!$verified.HasExited){$verified.Kill();[void]$verified.WaitForExit(5000)};$verified.Dispose()}
        if($child){if(!$child.HasExited){$child.Kill();[void]$child.WaitForExit(5000)};$child.Dispose()}
    }
    Remove-Item Function:Start-Process
    $source=$ast.Extent.Text
    Assert-Fixture ($source -match '\$attemptStarted -and \$lifecycleLock -and !\$diagnosticStartupDrainIncomplete') 'Top-level cleanup could retire the startup receipt before the observer exits.'
    $spawn=$source.Substring($source.IndexOf('$spawnDeadline='),$source.IndexOf("Set-LocalRunProgress 85")-$source.IndexOf('$spawnDeadline='))
    Assert-Fixture ($spawn.Contains('Get-ProvedServerHandle $live') -and $spawn.Contains('$identity=$live')) 'Server discovery did not retain the verified handle and its original identity.'
}
if($Case -in @('All','Console')){
    [IO.File]::WriteAllText($stdout,'retained stdout')
    $reader=[IO.File]::Open($stdout,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{Assert-LocalConsoleLogsAvailable}finally{$reader.Dispose()}
    $holder=[IO.File]::Open($stdout,'Open','Write',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{
        Assert-Failure {Assert-LocalConsoleLogsAvailable} '*local-server.stdout.log*'
        Assert-Fixture ($holder.CanWrite -and !$holder.SafeFileHandle.IsClosed) 'Preflight disturbed the existing writer.'
    }finally{$holder.Dispose()}
    Assert-LocalConsoleLogsAvailable
    Assert-Fixture ([IO.File]::ReadAllText($stdout) -ceq 'retained stdout' -and ![IO.File]::Exists($stderr)) 'Preflight changed retained bytes or created a missing file.'
    $source=$ast.Extent.Text
    $preflight=$source.LastIndexOf('Assert-LocalConsoleLogsAvailable',[StringComparison]::Ordinal)
    Assert-Fixture ($preflight -gt $source.IndexOf('        Stop-Local',[StringComparison]::Ordinal) -and $preflight -lt $source.IndexOf('::MaintainRuntimeHistory(',[StringComparison]::Ordinal)) 'Console preflight did not follow verified stop and precede history maintenance.'
}
if($Case -eq 'Host' -or ($Case -eq 'All' -and $HostDll)){
    if(!$HostDll -or ![IO.File]::Exists($HostDll)){throw 'Pass an isolated Host build using -HostDll.'}
    [IO.File]::WriteAllText($stdout,'occupied stdout')
    $holder=[IO.File]::Open($stdout,'Open','Write',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{
        $arguments=@($HostDll,'--root',$next,'--bounded-console')|ForEach-Object {ConvertTo-LocalCandidateArgument $_}
        $dotnet=(Get-Command dotnet -CommandType Application -ErrorAction Stop|Select-Object -First 1).Source
        $process=Start-Process -FilePath $dotnet -ArgumentList $arguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $work 'native.stdout') -RedirectStandardError (Join-Path $work 'native.stderr')
        try{
            [void]$process.Handle
            if(!$process.WaitForExit(15000)){$process.Kill();[void]$process.WaitForExit(5000);throw 'Occupied-stdout Host fixture timed out.'}
            Assert-Fixture ($process.ExitCode -eq 1) 'Host did not reject a competing stdout writer.'
        }finally{$process.Dispose()}
        Assert-Fixture ([IO.File]::Exists($stderr)) 'Host lost its original stdout-open failure before bounded stderr was available.'
        $failure=[IO.File]::ReadAllText($stderr)|ConvertFrom-Json
        Assert-Fixture ($failure.Outcome -eq 'StartupOrShutdownFailed' -and $failure.Error -match 'System.IO.IOException' -and $failure.Error -match 'local-server\.stdout\.log') 'Bounded stderr did not preserve the original stdout-open IOException.'
        Assert-Fixture (![IO.Directory]::Exists((Join-Path $runtime 'data'))) 'Host reached player storage during the stdout fixture.'
    }finally{$holder.Dispose()}
    Assert-Fixture ([IO.File]::ReadAllText($stdout) -ceq 'occupied stdout') 'Failed Host modified occupied stdout.'
    Write-Host ('Occupied stdout test evidence: '+$stderr)
}
Write-Output "PASS Windows PowerShell $($PSVersionTable.PSVersion): $checks startup diagnostic checks ($Case)."
