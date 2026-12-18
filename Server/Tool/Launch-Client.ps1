param([string]$Root=(Split-Path -Parent $PSScriptRoot),[switch]$CheckOnly)
$ErrorActionPreference='Stop'
try {
    $nextRoot=[IO.Path]::GetFullPath($Root)
    Push-Location -LiteralPath $nextRoot
    try {
        # The Host CLI shares effective configuration and verifies its own live
        # process/build before preparing the isolated launcher project bridge.
        $lines=@(& dotnet 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll' --root $nextRoot --prepare-client)
        if($LASTEXITCODE -ne 0){throw 'Next client preparation failed. Start this candidate server first.'}
        $receipt=($lines -join "`n") | ConvertFrom-Json
        if($receipt.Outcome -ne 'ClientLaunchPrepared'){throw 'Unexpected Next client preparation receipt.'}
        $arguments=@('--project',('"'+[string]$receipt.Project+'"'),'--server-verified')
        if($CheckOnly){$arguments+='--check'}
        # Use the immutable matched external launcher. --server-verified skips
        # its legacy startup controller; it only connects to this Next process.
        $launched=Start-Process -FilePath $receipt.Launcher -ArgumentList $arguments -WorkingDirectory $receipt.Project -WindowStyle Hidden -PassThru -Wait
        $entry_result=$launched.ExitCode
        $launched.Dispose()
        exit $entry_result
    } finally {Pop-Location}
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
