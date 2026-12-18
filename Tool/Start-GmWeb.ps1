[CmdletBinding()]
param([switch]$NoBrowser)
$ErrorActionPreference = 'Stop'
$settings = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$serverRoot = [IO.Path]::GetFullPath([string]$settings.ServerRoot)
$hostDll = Join-Path $serverRoot 'artifacts\bin\Serve100.Host\release\Serve100.Host.dll'
$baseUrl = 'http://127.0.0.1:' + [int]$settings.Port
function Read-GmStatus {
    try { Invoke-RestMethod -Uri ($baseUrl + '/api/s9a1/status') -TimeoutSec 2 } catch { $null }
}
$status = Read-GmStatus
if ($status -and ![string]::Equals([string]$status.root,$serverRoot,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'This port is already serving another S9A1 root. Do not send to the wrong server.'
}
if (!$status) {
    if (!(Test-Path -LiteralPath $hostDll)) { throw ('S9A1 Host not found: ' + $hostDll) }
    $logs = Join-Path $PSScriptRoot 'Logs'
    [IO.Directory]::CreateDirectory($logs) | Out-Null
    $stamp = [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff')
    $arguments = @('"'+$hostDll+'"','--gm-web','--root','"'+$serverRoot+'"','--assets','"'+[string]$settings.Assets+'"','--port',[string]$settings.Port)
    $process = Start-Process -FilePath ([string]$settings.Dotnet) -ArgumentList $arguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logs ($stamp+'.stdout.log')) -RedirectStandardError (Join-Path $logs ($stamp+'.stderr.log'))
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        Start-Sleep -Milliseconds 250
        $status = Read-GmStatus
        if ($process.HasExited) { throw ('GM adapter failed to start. See '+$logs) }
    } while (!$status -and [DateTime]::UtcNow -lt $deadline)
    if (!$status) { throw ('GM adapter did not become ready. See '+$logs) }
}
if (!$NoBrowser) { Start-Process $baseUrl }
Write-Output $baseUrl
