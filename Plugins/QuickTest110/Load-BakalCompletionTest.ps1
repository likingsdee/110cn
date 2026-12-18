param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$ClientDir,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDir).Path
$client = (Resolve-Path -LiteralPath $ClientDir).Path
if ((Split-Path -Leaf $client) -ne 'dnf110-bakal-flip-test-client') {
    throw '此入口仅供 dnf110-bakal-flip-test-client 隔离副本使用。'
}
$verification = Get-Content -Raw -Encoding utf8 (Join-Path $package 'verification.json') | ConvertFrom-Json
$dll = Join-Path $package 'DNF110QuickTest.dll'
if (!$verification.IsolatedBakalOnly -or $verification.Status -ne 'PASS' -or
    (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $verification.NativeDllSHA256) {
    throw '隔离插件构建证明或 DLL 摘要不匹配。'
}
$loader = Join-Path $package 'Loader/QuickTestLoader110.exe'
$args = @('--client-dir', $client, '--dll', $dll)
if ($VerifyOnly) {
    & $loader @args --verify-only
    exit $LASTEXITCODE
}
$exe = Join-Path $client 'DNF.exe'
$connections = Get-NetTCPConnection -RemoteAddress '127.0.0.2' -RemotePort 28482 -State Established -ErrorAction SilentlyContinue
$processes = @(
    foreach ($processId in ($connections.OwningProcess | Select-Object -Unique)) {
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if ($process.Path -and [StringComparer]::OrdinalIgnoreCase.Equals($process.Path, $exe)) { $process }
    }
)
if ($processes.Count -ne 1) {
    throw '先用 QT110_BAKAL_FLIP_TEST=1 启动隔离副本并进入 127.0.0.2:28482 测试频道。'
}
$process = $processes[0]
& $loader @args --pid ([string]$process.Id) --created-filetime ([string]$process.StartTime.ToFileTimeUtc()) --no-follow
exit $LASTEXITCODE
