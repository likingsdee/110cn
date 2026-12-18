$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskAudit = Join-Path $taskRoot 'artifacts\audit'
New-Item -ItemType Directory -Path $taskAudit -Force | Out-Null
$taskStdout = Join-Path $taskAudit 'default-start.stdout.jsonl'
$taskStderr = Join-Path $taskAudit 'default-start.stderr.txt'
$taskReceipt = Join-Path $taskAudit 'default-start.json'
$taskBuild = Get-Content -LiteralPath (Join-Path $taskRoot 'artifacts\build\identity.json') -Raw | ConvertFrom-Json
$taskHostAssemblies = @('Serve100.Host','Serve100.Protocol','Serve100.Game','Serve100.Infrastructure') | ForEach-Object {
    $taskDll = Join-Path $taskRoot ('artifacts\bin\Serve100.Host\release\' + $_ + '.dll')
    [pscustomobject]@{ Project=$_; Path=$taskDll; Sha256=(Get-FileHash -LiteralPath $taskDll -Algorithm SHA256).Hash }
}
$taskTracePath = Join-Path $taskRoot 'runtime\logs\frames.jsonl'
$taskPriorTraceLines = $(if (Test-Path -LiteralPath $taskTracePath) { @(Get-Content -LiteralPath $taskTracePath).Count } else { 0 })
$taskOriginalPorts = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in @(7001,10019) } | Select-Object LocalPort,OwningProcess)
foreach ($taskPort in @(7001,10019)) {
    if (Get-NetTCPConnection -LocalPort $taskPort -State Listen -ErrorAction SilentlyContinue) { throw "Test port already occupied: $taskPort" }
}
$taskProcess = Start-Process -FilePath $env:ComSpec -ArgumentList ('/d /c call "' + (Join-Path $taskRoot 'START_SERVER.bat') + '"') -WindowStyle Hidden -PassThru -RedirectStandardOutput $taskStdout -RedirectStandardError $taskStderr -WorkingDirectory $env:TEMP
# Cache the native handle before exit; Windows PowerShell Start-Process can
# otherwise return a null ExitCode after an exited process has been refreshed.
$null = $taskProcess.Handle
$taskClient = $null
try {
    $taskWatch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $taskProcess.Refresh()
        if ($taskProcess.HasExited) { throw 'Host exited before ready' }
        $taskReady = (Test-Path -LiteralPath $taskStdout) -and ((Get-Content -LiteralPath $taskStdout -Raw) -match 'FoundationReady')
        if (-not $taskReady) { Start-Sleep -Milliseconds 100 }
        if ($taskWatch.Elapsed.TotalSeconds -gt 30) { throw 'Readiness timeout' }
    } until ($taskReady)
    $taskClient = New-Object Net.Sockets.TcpClient
    $taskClient.Connect('127.0.0.1',10019)
    $taskPublic = Get-Content -LiteralPath (Join-Path $taskRoot 'tests\Serve100.Tests\Fixtures\PublicSamples.json') -Raw | ConvertFrom-Json
    $taskSample = @($taskPublic.Samples | Where-Object { $_.Name -eq 'retry_pcap0152_C2S_op4.bin' })
    if ($taskSample.Count -ne 1) { throw 'Missing independent audited public request sample' }
    $taskHex = $taskSample[0].FrameHex
    $taskBytes = New-Object byte[] ($taskHex.Length / 2)
    for ($taskIndex = 0; $taskIndex -lt $taskBytes.Length; $taskIndex++) { $taskBytes[$taskIndex] = [Convert]::ToByte($taskHex.Substring($taskIndex * 2,2),16) }
    $taskClient.GetStream().Write($taskBytes,0,$taskBytes.Length)
    $taskClient.ReceiveTimeout=5000
    $taskLogin=New-Object byte[] 70
    $taskRead=0
    while ($taskRead -lt 70) {
        $taskCount=$taskClient.GetStream().Read($taskLogin,$taskRead,70-$taskRead)
        if ($taskCount -eq 0) {throw 'Local account login EOF'}
        $taskRead+=$taskCount
    }
    if ($taskLogin[0] -ne 1 -or [BitConverter]::ToUInt16($taskLogin,1) -ne 1 -or [BitConverter]::ToUInt32($taskLogin,3) -ne 70) {throw 'Actual local login frame mismatch'}
    $taskEnd=New-Object byte[] 1
    if ($taskClient.GetStream().Read($taskEnd,0,1) -ne 0) {throw 'Unlisted select must not produce a fake success'}
    $taskClient.Close()
    & $env:ComSpec /d /c (Join-Path $taskRoot 'STOP_SERVER.bat')
    if ($LASTEXITCODE -ne 0) { throw 'STOP_SERVER failed' }
    if (-not $taskProcess.WaitForExit(15000)) { throw 'Normal stop timeout' }
    $taskProcess.Refresh()
    if ($taskProcess.ExitCode -ne 0) { throw "Host exit code: $($taskProcess.ExitCode)" }
    $taskPortsReleased = -not (@(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in @(7001,10019) }).Count)
    if (-not $taskPortsReleased) { throw 'Next ports still occupied' }
    $taskRawHex = [BitConverter]::ToString($taskBytes).Replace('-','')
    $taskTraces = @(Get-Content -LiteralPath $taskTracePath | Select-Object -Skip $taskPriorTraceLines | ForEach-Object { $_ | ConvertFrom-Json })
    if (-not ($taskTraces | Where-Object { $_.Outcome -eq 'RejectedProtocol' -and $_.Opcode -eq 4 -and $_.RawHex -eq $taskRawHex })) { throw 'Unlisted selection was not rejected' }
    $taskData = @{ TimeUtc=[DateTime]::UtcNow.ToString('o'); StartBat='START_SERVER.bat'; StopBat='STOP_SERVER.bat'; Ports=@(7001,10019); ExitCode=$taskProcess.ExitCode; PortsReleased=$taskPortsReleased; NormalShutdown=$true; LocalAccountLogin=$true; IllegalSelectionRejected=$true; ClientUI='NOT_OBSERVED'; OriginalListenersBefore=$taskOriginalPorts; Stdout=$taskStdout; Stderr=$taskStderr; Build=@{ SourceCommit=$taskBuild.SourceCommit; SourceTree=$taskBuild.SourceTree; BuildId=$taskBuild.BuildId; SourceDigest=$taskBuild.SourceDigest; SdkVersion=$taskBuild.SdkVersion; Dirty=$taskBuild.Dirty }; HostAssemblies=$taskHostAssemblies }
    $taskData | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $taskReceipt -Encoding UTF8
    Write-Output "Default BAT start/stop PASS; $taskReceipt"
} finally {
    if ($null -ne $taskClient) { $taskClient.Dispose() }
    $taskProcess.Refresh()
    if (-not $taskProcess.HasExited) { & $env:ComSpec /d /c ('call "' + (Join-Path $taskRoot 'STOP_SERVER.bat') + '"') }
    $taskProcess.Dispose()
}
