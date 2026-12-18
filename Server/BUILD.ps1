[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$Root = $PSScriptRoot,
    [switch]$Rebuild,
    [string]$RequestPath
)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($Root)
$taskShell = if ($env:OS -eq 'Windows_NT') {
    Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
} else { Join-Path $PSHOME 'pwsh' }
$taskBuildDirectory = Join-Path $taskRoot 'artifacts/build'
$taskPending = Join-Path $taskBuildDirectory ('pending-'+$Configuration.ToLowerInvariant()+'-identity.json')
$taskIdentity = Join-Path $taskBuildDirectory ('identity-'+$Configuration.ToLowerInvariant()+'.json')
$taskReceipt = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/' + $Configuration.ToLowerInvariant() + '/build-verified.json')
$taskExecutionReceipt = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/' + $Configuration.ToLowerInvariant() + '/execution-receipt.json')
$taskIdentityTool = Join-Path $taskRoot 'Tool/BuildIdentity.ps1'
$taskExit = 1
function Invoke-FrameworkBuildCommand([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Framework command failed (exit=$LASTEXITCODE): $File" }
}
Push-Location -LiteralPath $taskRoot
try {
    $taskRequestArguments = if ($RequestPath) { @('-RequestPath',$RequestPath) } else { @() }
    $taskExistingIdentity = $taskIdentity
    if (![IO.File]::Exists($taskExistingIdentity)) { $taskExistingIdentity = Join-Path $taskBuildDirectory 'identity.json' }
    if (!$Rebuild -and [IO.File]::Exists($taskExistingIdentity)) {
        & $taskShell -NoProfile -ExecutionPolicy Bypass -File $taskIdentityTool -Mode Reuse -Root $taskRoot -SnapshotPath $taskExistingIdentity -Output $taskExecutionReceipt -Configuration $Configuration @taskRequestArguments
        if ($LASTEXITCODE -eq 0) {
            Write-Host ('Reused verified '+$Configuration+' build; receipt '+$taskExecutionReceipt)
            exit 0
        }
        Write-Host 'Existing build cannot be reused; compiling current inputs.'
    }
    Invoke-FrameworkBuildCommand $taskShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',$taskIdentityTool,
        '-Mode','Capture','-Root',$taskRoot,'-Output',$taskPending,'-Configuration',$Configuration)
    Invoke-FrameworkBuildCommand 'dotnet' @('build',(Join-Path $taskRoot 'Serve100.Next.slnx'),
        '--configuration',$Configuration,'--nologo','--no-incremental','-warnaserror','-m:1','-nr:false','-p:UseSharedCompilation=false',('-p:FrameworkBuildIdentityFile='+$taskPending))
    Invoke-FrameworkBuildCommand $taskShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',$taskIdentityTool,
        '-Mode','Verify','-Root',$taskRoot,'-SnapshotPath',$taskPending,'-Output',$taskReceipt)
    # A failed attempt must not replace the last successful formal identity.
    [IO.File]::Copy($taskPending,$taskIdentity,$true)
    [IO.File]::Copy($taskPending,(Join-Path $taskBuildDirectory 'identity.json'),$true)
    Invoke-FrameworkBuildCommand $taskShell (@('-NoProfile','-ExecutionPolicy','Bypass','-File',$taskIdentityTool,
        '-Mode','Probe','-Root',$taskRoot,'-SnapshotPath',$taskIdentity,'-Output',$taskExecutionReceipt,'-Configuration',$Configuration)+$taskRequestArguments)
    $taskExit = 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
} finally { Pop-Location }
exit $taskExit
