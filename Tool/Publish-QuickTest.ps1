[CmdletBinding()]
param([string]$Root='',[string]$Output='',[string]$Compiler=$env:QUICKTEST100_COMPILER,[switch]$ResolveOnly)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$pluginSource=Join-Path $Root 'Plugins/QuickTest100'
if(!$Compiler){
    $localToolchain=Join-Path $pluginSource 'Work/Toolchain'
    if(Test-Path -LiteralPath $localToolchain){$found=Get-ChildItem -LiteralPath $localToolchain -Filter zig.exe -Recurse -File|Select-Object -First 1;if($found){$Compiler=$found.FullName}}
}
if(!$Compiler){
    $latest=Join-Path $pluginSource 'Work/latest-verified.txt'
    if(Test-Path -LiteralPath $latest){
        $report=Join-Path ([IO.File]::ReadAllText($latest).Trim()) 'verification.json'
        if(Test-Path -LiteralPath $report){$verified=Get-Content -LiteralPath $report -Raw|ConvertFrom-Json;if($verified.Status -eq 'PASS' -and [IO.File]::Exists([string]$verified.Compiler)){$Compiler=[string]$verified.Compiler}}
    }
}
if(!$Compiler){$found=Get-Command zig -CommandType Application -ErrorAction SilentlyContinue|Select-Object -First 1;if($found){$Compiler=$found.Source}}
if(!$Compiler -or ![IO.File]::Exists($Compiler)){throw 'Release 插件需要 Zig 0.16.0，请传入 -PluginCompiler <zig.exe> 或配置 QUICKTEST100_COMPILER。'}
$Compiler=[IO.Path]::GetFullPath($Compiler)
$version=& $Compiler version
if($LASTEXITCODE -ne 0 -or ([string]$version).Trim() -ne '0.16.0'){throw 'Release 插件要求 Zig 0.16.0。'}
if($ResolveOnly){return $Compiler}
if(!$Output -or (Test-Path -LiteralPath $Output)){throw 'QuickTest publish requires a new output directory.'}
$releaseName='bundled'
$release=Join-Path $Output ('releases/'+$releaseName)
[IO.Directory]::CreateDirectory($release)|Out-Null
$nativeSource=Join-Path $pluginSource 'native/quicktest100.c'
& $Compiler build-lib -dynamic -j2 -target x86_64-windows-gnu -O ReleaseFast -lc -cflags -fms-extensions -std=c11 -Wall -Wextra -Werror -O2 -- $nativeSource ('-femit-bin='+(Join-Path $release 'DNF100QuickTest.dll')) -luser32 -lshell32 -lole32 -luuid
if($LASTEXITCODE -ne 0){throw 'Release native QuickTest build failed.'}
# Do not include compiler intermediates or debug files in the runtime package.
Get-ChildItem -LiteralPath $release -File|Where-Object{$_.Name -ne 'DNF100QuickTest.dll'}|Remove-Item
& dotnet publish (Join-Path $pluginSource 'Loader/QuickTestLoader.csproj') -c Release -r win-x64 --self-contained true --nologo -p:DebugType=None -p:DebugSymbols=false -o $release
if($LASTEXITCODE -ne 0){throw 'Release self-contained QuickTest loader publish failed.'}
$files=@(Get-ChildItem -LiteralPath $release -File|ForEach-Object{
    if($_.Name -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*\.(exe|dll|json)$'){throw ('Unexpected QuickTest runtime file: '+$_.Name)}
    @{Name=$_.Name;SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
})
[IO.File]::WriteAllText((Join-Path $release 'manifest.json'),(@{Schema=2;Kind='QuickTestSelfContained';Files=$files}|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $Output 'current.json'),(@{Schema=1;Release=$releaseName}|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
. (Join-Path $Root 'ClientTools/QuickTest-Plugin.ps1')
[void](Get-QuickTestPackage $Output)
