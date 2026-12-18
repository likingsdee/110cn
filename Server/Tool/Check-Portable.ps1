[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string[]]$Group = @(),
    [string[]]$Case = @(),
    [string]$RerunFailed = '',
    [switch]$All,
    [switch]$List,
    [switch]$Rebuild
)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($Root)
$taskShell = if ($env:OS -eq 'Windows_NT') {
    Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
} else { Join-Path $PSHOME 'pwsh' }
$taskExit = 1
Push-Location -LiteralPath $taskRoot
try {
    . (Join-Path $taskRoot 'Tool/Test-Source.ps1') -DefineOnly -Configuration $Configuration
    $taskArguments = @('--suite','portable')
    foreach ($taskGroup in $Group) { $taskArguments += @('--group',$taskGroup) }
    foreach ($taskCase in $Case) { $taskArguments += @('--case',$taskCase) }
    if ($RerunFailed) { $taskArguments += @('--rerun-failed',$RerunFailed) }
    if ($All) { $taskArguments += '--all' }
    if ($List) { $taskArguments += '--list' }
    if ($Rebuild) { $taskArguments += '--rebuild' }
    $taskRequest = Get-TestSourceRequest $taskArguments
    $taskExit = Invoke-TestSourceRequest $taskRequest $taskRoot $Configuration
} catch { [Console]::Error.WriteLine($_.Exception.Message) }
finally { Pop-Location }
exit $taskExit
