param(
    [string]$OutputDirectory,
    [string]$ZigPath,
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $taskRoot 'Work\build' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ([string]::IsNullOrWhiteSpace($ZigPath)) { $ZigPath = $env:DIRECT_TRANSPORT_ZIG }
if ([string]::IsNullOrWhiteSpace($ZigPath)) { $ZigPath = $env:QUICKTEST100_COMPILER }
if ([string]::IsNullOrWhiteSpace($ZigPath)) {
    $command = Get-Command zig -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { $ZigPath = $command.Source }
}
if ([string]::IsNullOrWhiteSpace($ZigPath) -or !(Test-Path -LiteralPath $ZigPath -PathType Leaf)) {
    throw 'Provide an installed Zig 0.16.0 through -ZigPath, DIRECT_TRANSPORT_ZIG or QUICKTEST100_COMPILER. This build does not download tools.'
}
$compiler = [IO.Path]::GetFullPath($ZigPath)
$version = (& $compiler version | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $version -ne '0.16.0') { throw 'DirectTransport requires Zig 0.16.0.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
function Invoke-NativeBuild([string[]]$Arguments) {
    & $compiler @Arguments
    if ($LASTEXITCODE -ne 0) { throw "DirectTransport native compilation failed ($LASTEXITCODE)." }
}
$common = @('-j2','-target','x86_64-windows-gnu','-O','ReleaseFast','-lc','-cflags','-fms-extensions','-std=c11','-Wall','-Wextra','-Werror','--')
$libraries = @('-lws2_32','-luser32','-lsecur32','-lcrypt32','-lbcrypt')
$dll = Join-Path $output 'DNF100DirectTransport.dll'
Push-Location $taskRoot
try {
    Invoke-NativeBuild (@('build-lib','-dynamic','-fstrip','-fno-emit-implib') + $common + @('direct_transport.c',('-femit-bin='+$dll)) + $libraries)
    if ($RunTests) {
        $harness = Join-Path $output 'direct-transport-tests.exe'
        $testFlags = @('-j2','-target','x86_64-windows-gnu','-O','ReleaseFast','-lc','-cflags','-fms-extensions','-std=c11','-Wall','-Wextra','-Werror','-Wno-unused-function','-Wno-unused-variable','--')
        Invoke-NativeBuild (@('build-exe') + $testFlags + @('tests.c',('-femit-bin='+$harness)) + $libraries)
        & $harness
        if ($LASTEXITCODE -ne 0) { throw 'DirectTransport configuration tests failed.' }
        & $harness --dll $dll
        if ($LASTEXITCODE -ne 0) { throw 'DirectTransport production DLL boundary tests failed.' }
        & dotnet run --project (Join-Path $taskRoot 'Fixture\Fixture.csproj') -c Release -- $harness
        if ($LASTEXITCODE -ne 0) { throw 'DirectTransport TLS interoperability tests failed.' }
    }
    Write-Host ('Built DNF100DirectTransport.dll SHA256=' + (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash)
} finally { Pop-Location }
