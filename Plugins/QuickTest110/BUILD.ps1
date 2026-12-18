param(
    [string]$Compiler = $env:QUICKTEST110_COMPILER,
    [string]$ClientDir = 'C:\Games\110CN\110CN',
    [string]$Python = $env:QUICKTEST110_PYTHON,
    [switch]$BakalFlipOnly,
    [ValidateRange(1, 65535)][int]$BakalCloudPort
)
$ErrorActionPreference = 'Stop'
if ($BakalCloudPort) { throw 'Production Bakal injection is retired. Use the native server ending and the standalone 110CN launcher.' }
$taskRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$runDir = Join-Path $taskRoot ('Work\Verify-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $runDir -Force | Out-Null
$records = New-Object System.Collections.Generic.List[object]

function Resolve-Executable([string]$Value, [string[]]$Candidates) {
    if (-not [string]::IsNullOrWhiteSpace($Value)) {
        if (Test-Path -LiteralPath $Value -PathType Leaf) { return (Resolve-Path -LiteralPath $Value).Path }
        $cmd = Get-Command $Value -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd) { return $cmd.Source }
    }
    foreach ($c in $Candidates) {
        if (Test-Path -LiteralPath $c -PathType Leaf) { return (Resolve-Path -LiteralPath $c).Path }
        $cmd = Get-Command $c -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd) { return $cmd.Source }
    }
    throw "Executable not found: $Value ($($Candidates -join ', '))"
}

function Quote-WinArg([string]$Arg) {
    if ($Arg -eq '') { return '""' }
    if ($Arg -notmatch '[\s"]') { return $Arg }
    $escaped = $Arg -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    return '"' + $escaped + '"'
}

function Run-Checked([string]$Name, [string]$Exe, [string[]]$Arguments) {
    $argLine = ($Arguments | ForEach-Object { Quote-WinArg $_ }) -join ' '
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Exe
    $info.Arguments = $argLine
    $info.WorkingDirectory = $taskRoot
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables['DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER'] = '1'
    $process = [System.Diagnostics.Process]::Start($info)
    $outTask = $process.StandardOutput.ReadToEndAsync()
    $errTask = $process.StandardError.ReadToEndAsync()
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    if (-not $process.WaitForExit(180000)) {
        try { $process.Kill() } catch {}
        throw "$Name timed out after 180s"
    }
    $stdout = $outTask.GetAwaiter().GetResult()
    $stderr = $errTask.GetAwaiter().GetResult()
    $logFile = Join-Path $runDir ($Name + '.log')
    [IO.File]::WriteAllText($logFile, $stdout + $stderr, (New-Object System.Text.UTF8Encoding($false)))
    $sec = [Math]::Round($watch.Elapsed.TotalSeconds, 2)
    $records.Add([pscustomobject]@{ Name = $Name; ExitCode = $process.ExitCode; Seconds = $sec })
    Write-Host "$Name : exit=$($process.ExitCode) (${sec}s)"
    $code = $process.ExitCode
    $process.Dispose()
    if ($code -ne 0) {
        Write-Host ($stdout + $stderr)
        throw "$Name failed (exit=$code). See $logFile"
    }
}

try {
    $Compiler = Resolve-Executable $Compiler @('C:\ProgramData\mingw64\mingw64\bin\gcc.exe', 'gcc')
    $dotnet   = Resolve-Executable '' @('C:\Program Files\dotnet\dotnet.exe', 'dotnet')
    $Python   = Resolve-Executable $Python @('python', 'py')

    $dll = Join-Path $runDir $(if ($BakalCloudPort) { 'DNF110BakalCompletion.dll' } else { 'DNF110QuickTest.dll' })
    $nativeTest = Join-Path $runDir 'qt110-tests.exe'

    # 1. Build 64-bit native DLL with zero third-party runtime dependencies
    [string[]]$isolatedDefine = @()
    if ($BakalFlipOnly) { $isolatedDefine += '-DQT110_BAKAL_FLIP_ONLY' }
    if ($BakalCloudPort) { $isolatedDefine += @('-DQT110_BAKAL_CLOUD_ONLY', "-DQT110_BAKAL_CLOUD_PORT=$BakalCloudPort") }
    Run-Checked 'native-build' $Compiler (@($isolatedDefine) + @(
        '-shared', '-static-libgcc', '-std=c11', '-Wall', '-Wextra', '-Werror', '-O2', '-fno-strict-aliasing',
        'native/quicktest110.c', '-o', $dll, '-luser32'
    ))

    # 2. Verify DLL imports contain only built-in Windows/UCRT libraries
    $importCheckScript = @"
import struct, sys
b = open(sys.argv[1], 'rb').read()
pe = struct.unpack_from('<I', b, 0x3c)[0]
nsec, opt = struct.unpack_from('<HH', b, pe+6)[0], struct.unpack_from('<H', b, pe+20)[0]
imp_rva = struct.unpack_from('<I', b, pe+24+112+8)[0]
secs = [struct.unpack_from('<IIII', b, pe+24+opt+i*40+8) for i in range(nsec)]
def r2f(r):
    for vs, vr, rs, rr in secs:
        if vr <= r < vr+rs: return rr + (r - vr)
off = r2f(imp_rva)
imps = []
while True:
    orig, ts, fwd, nr, ft = struct.unpack_from('<IIIII', b, off)
    if not nr: break
    no = r2f(nr)
    imps.append(b[no:b.find(b'\0', no)].decode())
    off += 20
print('DLL Imports:', imps)
for m in imps:
    ml = m.lower()
    assert ml in ('kernel32.dll','user32.dll','msvcrt.dll','ucrtbase.dll') or ml.startswith('api-ms-win-crt-'), f'Unexpected non-system DLL import: {m}'
print('PASS zero third-party DLL dependencies')
"@
    $impPy = Join-Path $runDir 'check_imports.py'
    [IO.File]::WriteAllText($impPy, $importCheckScript, (New-Object System.Text.UTF8Encoding($false)))
    Run-Checked 'dll-imports-check' $Python @($impPy, $dll)

    # 3. Build and run native C11 unit tests (including real -O2 VEH fault recovery + DLL export test)
    Run-Checked 'native-tests-build' $Compiler @(
        '-static-libgcc', '-std=c11', '-Wall', '-Wextra', '-Werror', '-O2', '-fno-strict-aliasing',
        'native/qt110-tests.c', '-o', $nativeTest, '-luser32'
    )
    Run-Checked 'native-tests-run' $nativeTest @($dll)

    $bakalTests = Join-Path $runDir 'qt110-bakal-completion-tests.exe'
    Run-Checked 'bakal-completion-tests-build' $Compiler @(
        '-std=c11', '-Wall', '-Wextra', '-Werror', '-O2',
        'native/qt110-bakal-completion-tests.c', '-o', $bakalTests
    )
    Run-Checked 'bakal-completion-tests' $bakalTests @()

    # 4. Build QuickTestLoader110.exe
    $loaderDir = Join-Path $runDir 'Loader'
    $objDir = Join-Path $runDir 'Loader-obj\'
    $loaderCommand = 'build'
    $loaderExtras = @()
    if ($BakalCloudPort) {
        $loaderCommand = 'publish'
        $loaderExtras = @('-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true',
            '-p:EnableCompressionInSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:DebugType=None', '-p:DefineConstants=BAKAL_CLOUD_LOADER')
    }
    Run-Checked 'loader-build' $dotnet (@(
        $loaderCommand, 'Loader/QuickTestLoader110.csproj', '-c', 'Release', '-o', $loaderDir,
        "-p:BaseIntermediateOutputPath=$objDir", "-p:MSBuildProjectExtensionsPath=$objDir",
        '-m:1', '-nr:false', '-p:NuGetAudit=false'
    ) + $loaderExtras)
    $loader = Join-Path $loaderDir 'QuickTestLoader110.exe'

    # 5. Run Loader self-tests (PE validation + cross-process hidden window WH_GETMESSAGE test; never touches DNF.exe)
    Run-Checked 'loader-pe-tests' $loader @('--self-test')
    Run-Checked 'loader-window-tests' $loader @('--window-load-self-test', $dll)

    # 6. Static client verification against 110CN DNF.exe (read-only)
    $clientAudit = 'NOT_RUN'
    if (-not [string]::IsNullOrWhiteSpace($ClientDir) -and (Test-Path -LiteralPath (Join-Path $ClientDir 'DNF.exe') -PathType Leaf)) {
        $ClientDir = [IO.Path]::GetFullPath($ClientDir)
        Run-Checked 'loader-verify-only' $loader @('--verify-only', '--dll', $dll, '--client-dir', $ClientDir)
        Run-Checked 'native-static-audit' $Python @(
            'Audit-Native110.py',
            '--image', (Join-Path $ClientDir 'DNF.exe'),
            '--source', 'native/quicktest110.c',
            '--out', (Join-Path $runDir 'native-audit.json')
        )
        $clientAudit = 'PASS'
    } else {
        Write-Host 'Client static verification: NOT_RUN (pass -ClientDir pointing to 110CN folder).'
    }

    $uiExe = $null
    if (-not $BakalFlipOnly -and -not $BakalCloudPort) {
        # 7. Build WPF desktop UI (DNF110测试助手.exe) and assemble ready-to-run App directory
        $uiDir = Join-Path $runDir 'App'
        $uiObjDir = Join-Path $runDir 'Ui-obj\'
        Run-Checked 'ui-build' $dotnet @(
            'build', 'Ui/QuickTestUi110.csproj', '-c', 'Release', '-o', $uiDir,
            "-p:BaseIntermediateOutputPath=$uiObjDir", "-p:MSBuildProjectExtensionsPath=$uiObjDir",
            '-m:1', '-nr:false', '-p:NuGetAudit=false'
        )
        Copy-Item -LiteralPath $dll -Destination (Join-Path $uiDir 'DNF110QuickTest.dll') -Force
        Get-ChildItem -LiteralPath $loaderDir -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $uiDir $_.Name) -Force
        }
        $appOutDir = Join-Path $taskRoot 'App'
        New-Item -ItemType Directory -Path $appOutDir -Force | Out-Null
        Get-ChildItem -LiteralPath $uiDir -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $appOutDir $_.Name) -Force
        }
        $uiExe = Join-Path $appOutDir 'DNF110测试助手.exe'

    }

    $dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    $summary = [pscustomobject]@{
        Status                   = 'PASS'
        IsolatedBakalOnly        = [bool]$BakalFlipOnly
        CloudBakalPort           = $BakalCloudPort
        RunDirectory             = $runDir
        AppExecutable            = $uiExe
        Compiler                 = $Compiler
        ClientStaticVerification = $clientAudit
        RealGameAttach           = 'NOT_PERFORMED'
        NativeDllSHA256          = $dllHash
        LoaderSHA256             = (Get-FileHash -LiteralPath $loader -Algorithm SHA256).Hash
        Commands                 = $records
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $runDir 'verification.json'), ($summary | ConvertTo-Json -Depth 6), $utf8NoBom)
    [IO.File]::WriteAllText((Join-Path $taskRoot 'Work\latest-verified.txt'), $runDir, $utf8NoBom)
    Write-Host "PASS: $runDir"
    if ($uiExe) { Write-Host "UI EXE: $uiExe" }
    Write-Host "DLL SHA256: $dllHash"
} catch {
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $runDir 'failed-commands.json'), ($records | ConvertTo-Json -Depth 4), $utf8NoBom)
    throw
}
