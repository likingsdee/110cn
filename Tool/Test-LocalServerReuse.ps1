[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
. (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
$source=[IO.File]::ReadAllText((Join-Path $Root 'Tool/Local-Run.ps1'))
$ast=[Management.Automation.Language.Parser]::ParseInput($source,[ref]$null,[ref]$null)
foreach($name in @('Same-Path','Get-ReusableReadyServer','Get-RunInputsDigest')){
    $fn=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($fn.Extent.Text))
}
$work=Join-Path $Root ('Work/LocalServerReuseTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$checks=0
function Assert($value,$message){if(!$value){throw $message};$script:checks++}
# Test effective input binding with real content hashes, synthetic files only.
$next=Join-Path $work 'Server';[void][IO.Directory]::CreateDirectory((Join-Path $next 'config'))
$resource=Join-Path $work 'custom-pvf';[void][IO.Directory]::CreateDirectory($resource)
$client=Join-Path $work 'client';[void][IO.Directory]::CreateDirectory($client)
foreach($f in @('Script.pvf','sk.dat','profile.json','channel.etc')){[IO.File]::WriteAllText((Join-Path $resource $f),'initial')}
[IO.File]::WriteAllText((Join-Path $client 'Script.pvf'),'initial')
[IO.File]::WriteAllText((Join-Path $next 'config/server.json'),'{}')
[IO.File]::WriteAllText((Join-Path $next 'config/local.json'),'{}')
function Resolve-StartupPath($path,$base){return $path}
function Get-RuntimeValue($root,$section,$key){switch($key){'Pvf'{Join-Path $resource 'Script.pvf'}'ClientProfile'{Join-Path $resource 'profile.json'}'ChannelScript'{Join-Path $resource 'channel.etc'}'ClientDirectory'{$client}}}
$digest=Get-RunInputsDigest
Assert ($digest -eq (Get-RunInputsDigest)) 'Identical effective inputs did not match'
foreach($f in @((Join-Path $resource 'Script.pvf'),(Join-Path $resource 'profile.json'),(Join-Path $resource 'sk.dat'),(Join-Path $resource 'channel.etc'),(Join-Path $client 'Script.pvf'),(Join-Path $next 'config/local.json'))){
    $before=[IO.File]::ReadAllText($f);[IO.File]::WriteAllText($f,'changed')
    Assert ($digest -ne (Get-RunInputsDigest)) ('Changed input was reused: '+$f)
    [IO.File]::WriteAllText($f,$before)
}
$envName='SERVE100_NEXT_ReuseFixture__Value';$previous=[Environment]::GetEnvironmentVariable($envName)
try{[Environment]::SetEnvironmentVariable($envName,'changed');Assert ($digest -ne (Get-RunInputsDigest)) 'Environment override was ignored'}finally{[Environment]::SetEnvironmentVariable($envName,$previous)}
[void][IO.Directory]::CreateDirectory((Join-Path $next 'runtime'))
[IO.File]::WriteAllText((Join-Path $next 'runtime/player.db'),'mutable player data')
Assert ($digest -eq (Get-RunInputsDigest)) 'Player state incorrectly invalidated runtime resource identity'
# Ready server selection uses production logic with synthetic process observations.
$runtime=Join-Path $next 'runtime';$hostFile=Join-Path $work 'Host.dll';[IO.File]::WriteAllText($hostFile,'host')
$receiptFile='receipt';$readyFile='ready';$ClientDirectory=$client
$saved=[pscustomobject]@{RuntimeInputsDigest=$digest;ProjectRoot=$Root;ServerRoot=$next;RunId='run';Server=[pscustomobject]@{ProcessId=10;StartedUtcTicks=100};DiagnosticMonitor=[pscustomobject]@{ProcessId=20};ClientDirectory=$client}
$ready=[pscustomobject]@{RunId='run';ProcessId=10;StartedUtcTicks=100;HostPath=$hostFile;HostSha256=(Get-FileHash $hostFile).Hash;GamePort=10019;ChannelPort=7001}
$status=[pscustomobject]@{State='Ready';RunId='run';ProcessId=20}
$script:alive=$true;$script:buildMatch=$true
function Read-Json($path){switch($path){'receipt'{$saved}'ready'{$ready}default{$status}}}
function Match-Identity($identity){if($script:alive){return $identity}}
function Is-Server($identity){return $null -ne $identity}
function Get-DiagnosticSessionPath($receipt){Join-Path $work 'session.json'}
function Test-LocalServerBuildReusable($root,$installed){return $script:buildMatch}
Assert ($null -ne (Get-ReusableReadyServer)) 'Matching ready server was rejected'
foreach($field in @('ProcessId','StartedUtcTicks','RunId','HostSha256','HostPath','GamePort','ChannelPort')){
    $before=$ready.$field;$ready.$field='different'
    Assert ($null -eq (Get-ReusableReadyServer)) ('Ready mismatch accepted: '+$field)
    $ready.$field=$before
}
$script:alive=$false;Assert ($null -eq (Get-ReusableReadyServer)) 'Exited process reused';$script:alive=$true
$script:buildMatch=$false;Assert ($null -eq (Get-ReusableReadyServer)) 'Changed source/artifact reused';$script:buildMatch=$true
$saved.RuntimeInputsDigest='old';Assert ($null -eq (Get-ReusableReadyServer)) 'Changed resources reused';$saved.RuntimeInputsDigest=$digest
$status.State='Stopped';Assert ($null -eq (Get-ReusableReadyServer)) 'Stopped diagnostic owner reused';$status.State='Ready'
$ClientDirectory=Join-Path $work 'foreign-client';Assert ($null -eq (Get-ReusableReadyServer)) 'Different client accepted';$ClientDirectory=$client
$saved.RuntimeInputsDigest=$null;Assert ($null -eq (Get-ReusableReadyServer)) 'Legacy receipt without runtime identity reused'
# Execute production failure cleanup with effects replaced; a reused owner survives.
$from=$source.IndexOf('    # Close only identities created by this attempt')
$to=$source.IndexOf('    exit 1',$from)
$cleanup=[scriptblock]::Create($source.Substring($from,$to-$from))
function Owned-Clients($receipt){return @('new-client')}
function Stop-Verified($identity){$script:clientStops++}
function Stop-Local{$script:serverStops++}
$reusingServer=$true;$receipt=$saved;$launcherIdentity='new-client';$attemptStarted=$false;$lifecycleLock=$true
$script:clientStops=0;$script:serverStops=0
. $cleanup
Assert ($clientStops -eq 1 -and $serverStops -eq 0) 'Client failure stopped reused server'
$reusingServer=$false;$attemptStarted=$true
. $cleanup
Assert ($serverStops -eq 1) 'Failed new-server startup did not clean up'
# Read-only handoff validates the client/tool selection without rewriting config.
$clientSource=[IO.File]::ReadAllText((Join-Path $Root 'Tool/Client-Selection.ps1'))
$clientAst=[Management.Automation.Language.Parser]::ParseInput($clientSource,[ref]$null,[ref]$null)
$fn=$clientAst.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-StartupClientConfig'},$true)
. ([scriptblock]::Create($fn.Extent.Text))
[void][IO.Directory]::CreateDirectory((Join-Path $work 'ClientTools'))
[IO.File]::WriteAllText((Join-Path $work 'ClientTools/Resource-Launcher.ps1'),'# synthetic tools')
[IO.File]::WriteAllText((Join-Path $client 'DNF.exe'),'synthetic; never executed')
[IO.File]::WriteAllText((Join-Path $next 'config/local.json'),'{ "Gameplay": {} }')
$configBefore=[IO.File]::ReadAllText((Join-Path $next 'config/local.json'))
function Get-ClientSourceBuildPackage($ClientRoot){return @{Launcher=(Join-Path $client 'launcher.exe')}}
function Test-ClientDelegateLauncher{return $true}
function Save-StartupPvf{throw 'Read-only mode must not save PVF'}
$selected=Get-StartupClientConfig -Root $work -ClientDirectory $client -NonInteractive -ReadOnly
Assert ($selected.Client -eq $client -and $configBefore -ceq [IO.File]::ReadAllText((Join-Path $next 'config/local.json'))) 'Read-only selection changed configuration'
$rejected=$false;try{Get-StartupClientConfig -Root $work -ReadOnly -PrepareRuntimeInputs|Out-Null}catch{$rejected=$_.Exception.Message -like 'ReadOnly requires*'}
Assert $rejected 'Read-only selection allowed mutating preparation'
# Path validation still rejects traversal and parent junctions after optimization.
. (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
foreach($relative in @('../foreign','a/../b','./b','a//b')){
    $rejected=$false;try{Get-LocalCandidateChildPath $work $relative|Out-Null}catch{$rejected=$true}
    Assert $rejected ('Traversal accepted: '+$relative)
}
$junction=Join-Path $work 'linked';[void](New-Item -ItemType Junction -Path $junction -Target $client)
$rejected=$false;try{Assert-LocalCandidateNoReparse $work (Join-Path $junction 'DNF.exe')}catch{$rejected=$true}
Assert $rejected 'Parent junction accepted'
Assert-LocalCandidateNoReparse $work (Join-Path $work 'missing/sub/file')
Assert $true 'Missing candidate paths remain supported'
Write-Host ('PASS '+$checks+' ready-server, resource, environment and stale-owner checks; no live server or player database used.')
