#requires -Version 7.0
param(
    [string]$Compiler = $env:QUICKTEST100_COMPILER,
    [string]$ClientDir = $env:QUICKTEST100_CLIENT_DIR,
    [string]$Python = $env:QUICKTEST100_PYTHON
)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$runDir = Join-Path $taskRoot ('Work\Verify-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $runDir | Out-Null
$records = [Collections.Generic.List[object]]::new()
function Resolve-Executable([string]$Value, [string]$CommandName) {
    if (-not [string]::IsNullOrWhiteSpace($Value)) {
        if (Test-Path -LiteralPath $Value -PathType Leaf) { return (Resolve-Path -LiteralPath $Value).Path }
        $command = Get-Command $Value -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    } else {
        $command = Get-Command $CommandName -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    }
    if ($command) { return $command.Source }
    throw "Executable not found: $Value ($CommandName). Use an existing local installation; this script does not download tools."
}
# Every owned command: 180 seconds, 1536 MiB total process tree; process count is diagnostic only.
# This build never loads a DLL into the game or changes the game directory.
function Run-Checked([string]$Name, [string]$Exe, [string[]]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Exe
    $info.WorkingDirectory = $taskRoot
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.Environment['DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER'] = '1'
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    $started = $process.StartTime
    $expectedPath = [IO.Path]::GetFullPath($Exe)
    $outTask = $process.StandardOutput.ReadToEndAsync()
    $errTask = $process.StandardError.ReadToEndAsync()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $peakBytes = 0L; $peakCount = 1; $reason = $null
    while (-not $process.WaitForExit(1000)) {
        $snapshot = @(Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId,CreationDate,WorkingSetSize)
        $owned = [Collections.Generic.HashSet[uint32]]::new()
        [void]$owned.Add([uint32]$process.Id)
        do {
            $added = $false
            foreach ($entry in $snapshot) {
                if ($owned.Contains([uint32]$entry.ParentProcessId) -and $entry.CreationDate -ge $started -and $owned.Add([uint32]$entry.ProcessId)) { $added = $true }
            }
        } while ($added)
        $totalBytes = 0L
        foreach ($entry in $snapshot) { if ($owned.Contains([uint32]$entry.ProcessId)) { $totalBytes += [long]$entry.WorkingSetSize } }
        $peakBytes = [Math]::Max($peakBytes,$totalBytes)
        $peakCount = [Math]::Max($peakCount,$owned.Count)
        if ($watch.Elapsed.TotalSeconds -gt 180) { $reason = '180 second time budget' }
        elseif ($totalBytes -gt 1536MB) { $reason = '1536 MiB memory budget' }
        if ($reason) {
            $process.Refresh()
            if (-not $process.HasExited -and $process.StartTime -eq $started -and [IO.Path]::GetFullPath($process.MainModule.FileName) -eq $expectedPath) { $process.Kill($true) }
            $process.WaitForExit()
            break
        }
    }
    $stdout = $outTask.GetAwaiter().GetResult()
    $stderr = $errTask.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $runDir ($Name + '.log')),$stdout + $stderr,[Text.UTF8Encoding]::new($false))
    $records.Add([pscustomobject]@{ Name=$Name; ExitCode=$process.ExitCode; Seconds=[Math]::Round($watch.Elapsed.TotalSeconds,2); PeakTreeMiB=[Math]::Round($peakBytes/1MB,2); PeakTreeCount=$peakCount; BudgetFailure=$reason })
    Write-Host "$Name : exit=$($process.ExitCode) ($([Math]::Round($watch.Elapsed.TotalSeconds,2))s)"
    if ($reason -or $process.ExitCode -ne 0) { throw "$Name failed. $reason See $runDir\$Name.log" }
    $process.Dispose()
}
try {
    if ([string]::IsNullOrWhiteSpace($Compiler)) {
        $toolchainDir = Join-Path $taskRoot 'Work\Toolchain'
        if (Test-Path -LiteralPath $toolchainDir -PathType Container) {
            $localCompiler = Get-ChildItem -LiteralPath $toolchainDir -Filter zig.exe -Recurse -File | Sort-Object FullName | Select-Object -First 1
            if ($localCompiler) { $Compiler = $localCompiler.FullName }
        }
    }
    $Compiler = Resolve-Executable $Compiler 'zig'
    $dotnet = Resolve-Executable '' 'dotnet'
    $clientStaticVerification = 'NOT_RUN'
    if (-not [string]::IsNullOrWhiteSpace($ClientDir)) {
        $ClientDir = [IO.Path]::GetFullPath($ClientDir)
        foreach ($name in @('DNF.exe','去保护DNF.exe')) {
            if (-not (Test-Path -LiteralPath (Join-Path $ClientDir $name) -PathType Leaf)) { throw "Client static verification input not found: $ClientDir\$name" }
        }
        $Python = Resolve-Executable $Python 'python'
    }
    # The cc driver fans out MinGW jobs without a -j option. Use Zig's native
    # build commands so cold-cache builds stay inside the execution budget.
    $cc = @('-j2','-target','x86_64-windows-gnu','-O','ReleaseFast','-lc','-cflags','-fms-extensions','-std=c11','-Wall','-Wextra','-Werror','-O2','--')
    $dll = Join-Path $runDir 'DNF100QuickTest.dll'
    Run-Checked 'native-build' $Compiler (@('build-lib','-dynamic') + $cc + @('native/quicktest100.c',('-femit-bin='+$dll),'-luser32'))
    Run-Checked 'logic-build' $Compiler (@('build-exe') + $cc + @('native/quicktest-tests.c',('-femit-bin='+(Join-Path $runDir 'quicktest-tests.exe'))))
    Run-Checked 'enemy-target-build' $Compiler (@('build-exe') + $cc + @('native/enemy-target-tests.c',('-femit-bin='+(Join-Path $runDir 'enemy-target-tests.exe'))))
    Run-Checked 'input-filter-build' $Compiler (@('build-exe') + $cc + @('native/input-filter-tests.c',('-femit-bin='+(Join-Path $runDir 'input-filter-tests.exe'))))
    Run-Checked 'room-bootstrap-build' $Compiler (@('build-exe') + $cc + @('native/room-bootstrap-tests.c',('-femit-bin='+(Join-Path $runDir 'room-bootstrap-tests.exe'))))
    Run-Checked 'ui-log-build' $Compiler (@('build-exe') + $cc + @('native/ui-log-tests.c',('-femit-bin='+(Join-Path $runDir 'ui-log-tests.exe'))))
    Run-Checked 'ui-log-bridge-build' $Compiler (@('build-exe') + $cc + @('native/ui-log-bridge-tests.c',('-femit-bin='+(Join-Path $runDir 'ui-log-bridge-tests.exe'))))
    Run-Checked 'audio-trace-build' $Compiler (@('build-exe') + $cc + @('native/audio-trace-tests.c',('-femit-bin='+(Join-Path $runDir 'audio-trace-tests.exe'))))
    Run-Checked 'install-build' $Compiler (@('build-exe') + $cc + @('native/install-tests.c',('-femit-bin='+(Join-Path $runDir 'install-tests.exe'))))
    Run-Checked 'hook-threads-build' $Compiler (@('build-exe') + $cc + @('native/hook-threads-tests.c',('-femit-bin='+(Join-Path $runDir 'hook-threads-tests.exe'))))
    Run-Checked 'logic-tests' (Join-Path $runDir 'quicktest-tests.exe') @()
    Run-Checked 'enemy-target-tests' (Join-Path $runDir 'enemy-target-tests.exe') @()
    Run-Checked 'input-filter-tests' (Join-Path $runDir 'input-filter-tests.exe') @()
    Run-Checked 'room-bootstrap-tests' (Join-Path $runDir 'room-bootstrap-tests.exe') @()
    Run-Checked 'ui-log-tests' (Join-Path $runDir 'ui-log-tests.exe') @()
    Run-Checked 'ui-log-bridge-tests' (Join-Path $runDir 'ui-log-bridge-tests.exe') @()
    Run-Checked 'audio-trace-tests' (Join-Path $runDir 'audio-trace-tests.exe') @()
    Run-Checked 'install-tests' (Join-Path $runDir 'install-tests.exe') @($dll)
    Run-Checked 'hook-threads-tests' (Join-Path $runDir 'hook-threads-tests.exe') @()
    $loaderDir = Join-Path $runDir 'Loader'
    $objDir = Join-Path $runDir 'Loader-obj\'
    Run-Checked 'loader-build' $dotnet @('build','Loader/QuickTestLoader.csproj','-c','Release','-o',$loaderDir,"-p:BaseIntermediateOutputPath=$objDir","-p:MSBuildProjectExtensionsPath=$objDir",'-m:1','-nr:false')
    $loader = Join-Path $loaderDir 'QuickTestLoader.exe'
    Run-Checked 'loader-tests' $loader @('--self-test')
    Run-Checked 'loader-options-tests' $loader @('--loader-options-self-test')
    Run-Checked 'loader-load-tests' $loader @('--remote-load-self-test',$dll)
    Run-Checked 'loader-window-tests' $loader @('--window-load-self-test',$dll)
    if (-not [string]::IsNullOrWhiteSpace($ClientDir)) {
        Run-Checked 'loader-verify-only' $loader @('--verify-only','--dll',$dll,'--client-dir',$ClientDir)
        Run-Checked 'native-audit' $Python @('Audit-Native.py','--image',(Join-Path $ClientDir '去保护DNF.exe'),'--out',(Join-Path $runDir 'native-audit.json'))
        $clientStaticVerification = 'PASS'
    } else {
        Write-Host 'Client static verification: NOT_RUN (pass -ClientDir or set QUICKTEST100_CLIENT_DIR).'
    }
    $sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'native'),(Join-Path $taskRoot 'Loader') -File | Where-Object { $_.Extension -in '.c','.h','.cs','.csproj' }) + @(Get-Item -LiteralPath (Join-Path $taskRoot 'BUILD.ps1'),(Join-Path $taskRoot 'Audit-Native.py'))
    $sourceHashes = @($sourceFiles | ForEach-Object { [pscustomobject]@{ File=[IO.Path]::GetRelativePath($taskRoot,$_.FullName); SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
    [pscustomobject]@{ Status='PASS'; RunDirectory=$runDir; Compiler=$Compiler; ClientStaticVerification=$clientStaticVerification; GameUI='NOT_OBSERVED'; RealGameAttach='NOT_PERFORMED'; Commands=$records; Sources=$sourceHashes; NativeDllSHA256=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $runDir 'verification.json') -Encoding utf8
    Set-Content -LiteralPath (Join-Path $taskRoot 'Work\latest-verified.txt') -Value $runDir -Encoding utf8
    Write-Host "PASS: $runDir"
} catch {
    $records | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runDir 'failed-commands.json') -Encoding utf8
    throw
}
