[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ClientDirectory,
    [string]$OutputDirectory='',
    [string]$NuGetPackages='',
    [string]$ZigPath='',
    [switch]$LauncherOnly
)
$ErrorActionPreference='Stop'
$repoRoot=Split-Path -Parent $PSScriptRoot
if(!$OutputDirectory){$OutputDirectory=Join-Path $repoRoot ('artifacts/CloudRelease/'+(Get-Date -Format 'yyyyMMdd-HHmmss'))}
$outputRoot=[IO.Path]::GetFullPath($OutputDirectory)
$clientRoot=[IO.Path]::GetFullPath($ClientDirectory)
if((Get-FileHash -LiteralPath (Join-Path $clientRoot 'DNF.exe') -Algorithm SHA256).Hash -ne 'C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B'){
    throw 'Select the matching S9A1 100CN client directory.'
}
foreach($name in @('Script.pvf','sk.dat')){
    if(!(Test-Path -LiteralPath (Join-Path $clientRoot $name) -PathType Leaf)){throw ('Missing client resource: '+$name)}
}
[IO.Directory]::CreateDirectory($outputRoot)|Out-Null
$common=@('-c','Release','--self-contained','true','-p:RuntimeFrameworkVersion=10.0.5','-p:TargetLatestRuntimePatch=false','-p:NuGetAudit=false','-p:DebugType=None','-p:DebugSymbols=false')
if($NuGetPackages){$common+=@(('-p:RestorePackagesPath='+[IO.Path]::GetFullPath($NuGetPackages)),'--configfile',(Join-Path $PSScriptRoot 'NuGet.Offline.config'))}
function Publish-CloudProject([string]$Project,[string]$Runtime,[string]$Destination,[string[]]$Extra=@()){
    & dotnet publish $Project @common '-r' $Runtime ('-p:AppHostRuntimeIdentifier='+$Runtime) '-o' $Destination @Extra
    if($LASTEXITCODE -ne 0){throw ('Publish failed: '+$Project)}
}
& (Join-Path $PSScriptRoot 'UI/Prepare-ClientAssets.ps1') -ClientDirectory $clientRoot
$launcherRoot=Join-Path $outputRoot 'Launcher'
$toolsRoot=Join-Path $launcherRoot 'ClientTools'
Publish-CloudProject (Join-Path $repoRoot 'ClientTools/Launcher/DNF100Launcher.csproj') 'win-x64' (Join-Path $toolsRoot 'Launcher')
& (Join-Path $repoRoot 'ClientTools/DirectTransport/Build.ps1') -OutputDirectory (Join-Path $toolsRoot 'Launcher') -ZigPath $ZigPath
$launcherPin=(Get-FileHash -LiteralPath (Join-Path $toolsRoot 'Launcher/DNF100Launcher.exe') -Algorithm SHA256).Hash
Publish-CloudProject (Join-Path $repoRoot 'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.csproj') 'win-x64' (Join-Path $toolsRoot 'ResourceCompatibility') @('-p:DelegateResourcePathsExternal=true',('-p:DelegateLauncherSHA256='+$launcherPin))
$toolFiles=@(Get-ChildItem -LiteralPath $toolsRoot -File -Recurse | Where-Object {$_.Name -ne 'cloud-tools.json'} | ForEach-Object {
    $relative=$_.FullName.Substring($toolsRoot.Length+1).Replace('\','/')
    [ordered]@{path=$relative;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
})
[IO.File]::WriteAllText((Join-Path $toolsRoot 'cloud-tools.json'),([ordered]@{schema=1;files=$toolFiles}|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
Publish-CloudProject (Join-Path $PSScriptRoot 'UI/DNF100CloudLauncher.csproj') 'win-x64' $launcherRoot @('-p:PublishSingleFile=true','-p:EnableCompressionInSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Launcher-README.txt') -Destination (Join-Path $launcherRoot 'README.txt')
if($LauncherOnly){
    Copy-Item -LiteralPath (Join-Path $repoRoot 'Licenses') -Destination (Join-Path $launcherRoot 'Licenses') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE_STATUS.md'),(Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination $launcherRoot
    Write-Output $outputRoot
    return
}
$cloudRoot=Join-Path $outputRoot 'CloudServer'
$gameRoot=Join-Path $cloudRoot 'game'
Publish-CloudProject (Join-Path $repoRoot 'Server/src/Serve100.Host/Serve100.Host.csproj') 'linux-x64' $gameRoot
Publish-CloudProject (Join-Path $PSScriptRoot 'Gateway/HF100.CloudGateway.csproj') 'linux-x64' (Join-Path $cloudRoot 'gateway')
[IO.Directory]::CreateDirectory((Join-Path $gameRoot 'config'))|Out-Null
$serverConfig=Get-Content -LiteralPath (Join-Path $repoRoot 'Server/config/server.json') -Raw|ConvertFrom-Json
$serverConfig.Server.MaximumConnections=128
$serverConfig.Server.Address='0.0.0.0'
$serverConfig.Server | Add-Member -NotePropertyName CloudDirectEnabled -NotePropertyValue $true -Force
# configure-tls.sh supplies the advertised IPv4 to both services through cloud.env.
[IO.File]::WriteAllText((Join-Path $gameRoot 'config/server.json'),($serverConfig|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
$localConfig=Get-Content -LiteralPath (Join-Path $repoRoot 'Server/config/local.example.json') -Raw|ConvertFrom-Json
$localConfig.Gameplay.GmAccounts=@()
# This cloud bundle includes the launcher that negotiates the native140 profile.
$localConfig.Gameplay | Add-Member -NotePropertyName NativeTownProfile140 -NotePropertyValue $true -Force
[IO.File]::WriteAllText((Join-Path $gameRoot 'config/local.json'),($localConfig|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $repoRoot 'Server/config/local.example.json') -Destination (Join-Path $gameRoot 'config/local.example.json')
Copy-Item -LiteralPath (Join-Path $repoRoot 'Server/Data') -Destination (Join-Path $gameRoot 'Data') -Recurse
Copy-Item -LiteralPath (Join-Path $clientRoot 'Script.pvf') -Destination (Join-Path $gameRoot 'Data/Pvf/Script.pvf')
Copy-Item -LiteralPath (Join-Path $clientRoot 'sk.dat') -Destination (Join-Path $gameRoot 'Data/Pvf/sk.dat')
foreach($package in @($launcherRoot,$cloudRoot)){
    Copy-Item -LiteralPath (Join-Path $repoRoot 'Licenses') -Destination (Join-Path $package 'Licenses') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE_STATUS.md'),(Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination $package
}
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Deployment') -File | Copy-Item -Destination $cloudRoot
Write-Output $outputRoot
