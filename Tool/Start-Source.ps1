# Source checkout startup. Matched server resources are bundled; no runtime or client is examined.
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$sourceArguments=@($args)
$sourceSnapshotOnly=$sourceArguments -contains '--snapshot-only'
$sourceArguments=@($sourceArguments | Where-Object {$_ -ne '--snapshot-only'})
$sourceRoot=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$sourceNext=Join-Path $sourceRoot 'Server'
$sourceHost=Join-Path $sourceNext 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
$sourceReadyRoot=$sourceNext
for($sourceIndex=0;$sourceIndex -lt $sourceArguments.Count-1;$sourceIndex++) {
    if($sourceArguments[$sourceIndex] -eq '--root') {
        $sourceReadyRoot=[IO.Path]::GetFullPath([string]$sourceArguments[$sourceIndex+1])
    }
}
try {
    $sourceOperation=@($sourceArguments | Where-Object {$_ -in @('--request-stop','--prepare-client','--check-inputs')}).Count -gt 0
    if(!$sourceOperation) {
        $sourceReady=Join-Path $sourceReadyRoot 'runtime/next-ready.json'
        if([IO.File]::Exists($sourceReady)) {
            $sourceRunning=$false
            try {
                $sourceMetadata=[IO.File]::ReadAllText($sourceReady) | ConvertFrom-Json
                $sourceProcess=[Diagnostics.Process]::GetProcessById([int]$sourceMetadata.ProcessId)
                try {
                    $sourceRunning=!$sourceProcess.HasExited -and
                        $sourceProcess.StartTime.ToUniversalTime().Ticks -eq [long]$sourceMetadata.StartedUtcTicks -and
                        [string]::Equals([IO.Path]::GetFullPath([string]$sourceMetadata.HostPath),$sourceHost,[StringComparison]::OrdinalIgnoreCase)
                } finally {$sourceProcess.Dispose()}
            } catch { $sourceRunning=$false }
            if($sourceRunning){throw 'This source server is already running. Use STOP_SERVER.bat before rebuilding or starting it again.'}
        }
    }
    if(!$sourceOperation) {
        & (Join-Path $PSScriptRoot 'Check-Resources.ps1') -Root $sourceRoot -FrameworkRoot $sourceReadyRoot
        if($LASTEXITCODE -ne 0){throw 'Required server resource verification failed. Read the file-specific error above.'}
    }
    if(!(Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
        throw 'Missing .NET 10 SDK. Install it, reopen the terminal, and run START_SERVER.bat again.'
    }
    if(!$sourceOperation -or ![IO.File]::Exists($sourceHost)) {
        $sourceSdks=@(& dotnet --list-sdks)
        if($LASTEXITCODE -ne 0 -or !@($sourceSdks | Where-Object {$_ -match '^10\.0\.'}).Count) {
            throw 'Source startup requires the .NET 10 SDK, not only Runtime. See README.md.'
        }
        $sourceLocal=Join-Path $sourceNext 'config/local.json'
        if(![IO.File]::Exists($sourceLocal)) {
            [IO.File]::Copy((Join-Path $sourceNext 'config/local.example.json'),$sourceLocal,$false)
            Write-Host 'Created config/local.json with server Data paths; existing local configuration is preserved.'
        }
        if($sourceSnapshotOnly){exit 0}
        Write-Host 'Building source before startup. The first build may restore NuGet dependencies.'
        & (Join-Path $sourceRoot 'Tool/Commands/BUILD.bat')
        if($LASTEXITCODE -ne 0){throw 'Source build failed. Read the build error above; the server was not started.'}
    }
    Write-Host 'Starting the independent server. Wait for ResourceReady and FoundationReady.'
    & (Join-Path $sourceNext 'START_SERVER.bat') @sourceArguments
    exit $LASTEXITCODE
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
