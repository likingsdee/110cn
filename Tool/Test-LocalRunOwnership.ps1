[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -ne 5){
    & "$env:SystemRoot/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Root $Root
    exit $LASTEXITCODE
}
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $Root 'Tool/Local-Run.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors -join "`n")}
foreach($name in @('Same-Path','Is-Server','Find-Servers','Assert-LocalGamePortsAvailable')){
    $node=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true)
    if(!$node){throw "Missing function: $name"}
    . ([scriptblock]::Create($node.Extent.Text))
}
$dotnet='C:\Program Files\dotnet\dotnet.exe'
$next='E:\Synthetic project\Server'
$hostFile=Join-Path $next 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
$readyFile='unused fixture receipt'
$checks=0
function Assert-Ownership([bool]$Actual,[bool]$Expected,[string]$Name){
    if($Actual -ne $Expected){throw "Ownership mismatch: $Name"}
    $script:checks++
}
function Process-Row([int]$Id,[string]$HostArgument,[string]$RootArgument,[string]$Executable=$dotnet){
    return [pscustomobject]@{ProcessId=$Id;StartedUtcTicks=123456789;ExecutablePath=$Executable;CommandLine=('"'+$Executable+'" "'+$HostArgument+'" --root "'+$RootArgument+'" --bounded-console')}
}
foreach($pair in @(@($hostFile,$next),@($hostFile,'E:\Synthetic project/Server'),@($hostFile.Replace('\','/'),$next.Replace('\','/')))){
    Assert-Ownership (Is-Server (Process-Row 11 $pair[0] $pair[1])) $true 'exact owner with equivalent Windows separators'
}
foreach($pair in @(@($hostFile,($next+'-other')),@(($hostFile+'-other'),$next),@($hostFile.Replace('Synthetic project','Foreign project'),$next),@($hostFile,$next.Replace('Synthetic project','Foreign project')))){
    Assert-Ownership (Is-Server (Process-Row 12 $pair[0] $pair[1])) $false 'foreign or prefix-only match'
}
Assert-Ownership (Is-Server (Process-Row 13 $hostFile $next 'C:\Other runtime\dotnet.exe')) $false 'foreign executable'
$script:owned=Process-Row 11 $hostFile 'E:\Synthetic project/Server'
$script:foreign=Process-Row 12 $hostFile ($next+'-other')
$script:ready=$null
function Read-Json($Path){return $script:ready}
function Get-CimInstance {param($ClassName,$Filter) return @($script:owned,$script:foreign)}
function Process-Identity([int]$ProcessId){if($ProcessId -eq 11){return $script:owned};return $script:foreign}
Assert-Ownership (@(Find-Servers).Count -eq 1 -and @(Find-Servers)[0].ProcessId -eq 11) $true 'interrupted startup without receipt'
$script:ready=[pscustomobject]@{HostPath=$hostFile;ProcessId=11;StartedUtcTicks=123456789}
Assert-Ownership (@(Find-Servers).Count -eq 1) $true 'ready and enumeration deduplicate same owner'
Remove-Item Function:Get-CimInstance
$listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start();$port=$listener.LocalEndpoint.Port
try{
    $failure=''
    try{Assert-LocalGamePortsAvailable @($port)}catch{$failure=$_.Exception.Message}
    Assert-Ownership ($failure.Contains([string]$port) -and $failure.Contains('stop-server.bat')) $true 'occupied endpoint reports port and recovery action'
    Assert-Ownership $listener.Server.IsBound $true 'preflight leaves the existing listener running'
}finally{$listener.Stop()}
Assert-LocalGamePortsAvailable @($port)
$checks++
$timeout=$ast.ParamBlock.Parameters | Where-Object {$_.Name.VariablePath.UserPath -eq 'ReadyTimeoutSeconds'}
Assert-Ownership ($timeout.DefaultValue.SafeGetValue() -eq 600) $true 'cold startup has the documented bounded 600-second default'
$call=$ast.FindAll({param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Assert-LocalGamePortsAvailable'},$true)
Assert-Ownership ($call.Count -eq 1 -and $call[0].Extent.StartOffset -lt $ast.Extent.Text.IndexOf('$clientInfo=Prepare-LocalConfig')) $true 'port preflight precedes client preparation and compilation'
Write-Output "PASS Windows PowerShell $($PSVersionTable.PSVersion): $checks ownership and port checks; Local-Run ParseFile passed."
