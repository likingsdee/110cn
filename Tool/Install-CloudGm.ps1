[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$GmDirectory,
    [string]$HostName = '103.236.92.250',
    [string]$UserName = 'root',
    [Parameter(Mandatory=$true)][string]$IdentityFile,
    [Parameter(Mandatory=$true)][Guid]$ExpectedDatabaseId,
    [ValidateRange(1,65535)][int]$Port = 17871,
    [ValidateRange(1,65535)][int]$RemotePort = 17871,
    [string]$SshPath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
if ($Port -ne $RemotePort) { throw 'Port and RemotePort must be equal: SSH preserves the GM Host/Origin port, which must match the remote GM listener.' }
if ([Uri]::CheckHostName($HostName) -eq [UriHostNameType]::Unknown) { throw 'Specify a valid SSH host name or IP address.' }
if ($UserName -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]*[$]?$') { throw 'Specify a valid SSH user name.' }
if ($ExpectedDatabaseId -eq [Guid]::Empty) { throw 'ExpectedDatabaseId must be the nonempty database GUID of the intended server.' }
if (!(Test-Path -LiteralPath $GmDirectory -PathType Container)) { throw 'GmDirectory must select an existing GM directory.' }
$gm = (Resolve-Path -LiteralPath $GmDirectory).ProviderPath.TrimEnd('\')
$parent = Split-Path -Parent $gm
if (!$parent) { throw 'GmDirectory must have a parent directory for the GM launcher.' }
if (!(Test-Path -LiteralPath $IdentityFile -PathType Leaf)) { throw 'The SSH identity file does not exist.' }
$identity = (Resolve-Path -LiteralPath $IdentityFile).ProviderPath
if ([string]::IsNullOrWhiteSpace($SshPath)) {
    $command = Get-Command ssh -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $SshPath = $command.Source
}
if (!(Test-Path -LiteralPath $SshPath -PathType Leaf)) { throw 'The selected SSH executable does not exist.' }
$ssh = (Resolve-Path -LiteralPath $SshPath).ProviderPath
$source = Join-Path $PSScriptRoot 'Start-CloudGm.ps1'
if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Start-CloudGm.ps1 must be beside this installer.' }

$adapter = Join-Path $gm 'S9A1Cloud'
$entry = Join-Path $parent '启动GM.cmd'
if (Test-Path -LiteralPath $entry -PathType Container) { throw 'The GM launcher path is a directory.' }
# Keep the CMD independent of the absolute install path and forward switches
# such as -NoBrowser to the installed Windows PowerShell 5.1 entry.
$folder = (Split-Path -Leaf $gm).Replace('%','%%')
$body = @(
    '@echo off',
    'setlocal DisableDelayedExpansion',
    ('"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0' + $folder + '\S9A1Cloud\Start-CloudGm.ps1" %*'),
    'set "GM_EXIT_CODE=%errorlevel%"',
    'if not "%GM_EXIT_CODE%"=="0" pause',
    'exit /b %GM_EXIT_CODE%'
) -join "`r`n"
$body += "`r`n"
$encoding = [Text.Encoding]::Default
if ($encoding.GetString($encoding.GetBytes($body)) -cne $body) { throw 'The GM folder name cannot be represented in the Windows CMD encoding; use an ASCII folder name such as GM.' }
[IO.Directory]::CreateDirectory($adapter) | Out-Null
if (Test-Path -LiteralPath $entry -PathType Leaf) {
    $backup = Join-Path $adapter ('启动GM.original-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N') + '.cmd')
    Copy-Item -LiteralPath $entry -Destination $backup -ErrorAction Stop
}
$target = Join-Path $adapter 'Start-CloudGm.ps1'
if (![string]::Equals([IO.Path]::GetFullPath($source),[IO.Path]::GetFullPath($target),[StringComparison]::OrdinalIgnoreCase)) {
    Copy-Item -LiteralPath $source -Destination $target -Force
}
$settings = [ordered]@{
    HostName = $HostName
    UserName = $UserName
    IdentityFile = $identity
    ExpectedDatabaseId = $ExpectedDatabaseId.ToString('D')
    Port = $Port
    RemotePort = $RemotePort
    SshPath = $ssh
}
[IO.File]::WriteAllText((Join-Path $adapter 'settings.json'),($settings | ConvertTo-Json),[Text.UTF8Encoding]::new($true))
[IO.File]::WriteAllText($entry,$body,$encoding)
Write-Output ('Installed cloud GM entry: ' + $entry)
Write-Output 'Installation only: no SSH connection was started.'
