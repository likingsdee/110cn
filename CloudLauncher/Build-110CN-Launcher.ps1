[CmdletBinding()]
param(
    [string]$ClientAssets = (Join-Path $PSScriptRoot 'UI110/ClientAssets'),
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$assets = (Resolve-Path -LiteralPath $ClientAssets).Path
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $destination) {
    throw "Provide a new release directory: $destination"
}
$published = Join-Path $destination 'build'
$package = Join-Path $destination 'Launcher110'
$publishArgs = @(
    'publish', (Join-Path $PSScriptRoot 'UI110/DNF110CloudLauncher.csproj'), '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true', '-m:1', '-nr:false', '-p:NuGetAudit=false', '-p:PublishSingleFile=true',
    '-p:EnableCompressionInSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=None',
    "-p:Launcher110AssetsDirectory=$assets",
    '-o', $published
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'DNF110 launcher publish failed.' }
New-Item -ItemType Directory -Path $package | Out-Null
Copy-Item -LiteralPath (Join-Path $published 'DNF110CloudLauncher.exe') -Destination $package
Get-ChildItem -LiteralPath $package -File -Recurse | Get-FileHash -Algorithm SHA256
