#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('All','Compile','Server','Client','Prepare')]
    [string]$Target = 'All',
    [string]$Inputs,
    [switch]$Download,
    [string]$DnfPath,
    [string]$GatewayUrl,
    [string]$CertificateSha256,
    [string]$Version,
    [string]$OutputDirectory,
    [string]$NuGetPackages
)
$ErrorActionPreference = 'Stop'

function Resolve-BuildPath([string]$Path) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
}
function Invoke-BuildDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet 执行失败，退出码 $LASTEXITCODE" }
}

$Target = @('All','Compile','Server','Client','Prepare') -eq $Target | Select-Object -First 1
$project = Join-Path $PSScriptRoot 'CloudLauncher'
$packer = Join-Path $project 'ClientPack110'
$specPath = Join-Path $packer 'inputs.json'
$spec = Get-Content -LiteralPath $specPath -Raw | ConvertFrom-Json
if (!$Version) { $Version = $spec.version }
if ($Version -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9._-]{0,79}\z') { throw '版本号应以字母或数字开头，仅允许字母、数字、点、下划线和短横线，最长 80 字符。' }
if ($Download -and $Inputs) { throw '-Download 和 -Inputs 只能选择一项。' }
if ($Target -eq 'Compile' -and ($Download -or $Inputs -or $DnfPath)) { throw 'Compile 目标无需素材。' }
if ($GatewayUrl -or $CertificateSha256) {
    if ($Target -notin 'All','Client') { throw '只有 All 和 Client 目标会构建登录器。' }
    $uri = [uri]$GatewayUrl
    if (!$uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
        $uri.AbsolutePath -ne '/' -or !$uri.Host -or !$uri.Port) { throw '请提供形如 https://host:7443 的网关根地址。' }
    $GatewayUrl = $uri.GetLeftPart([UriPartial]::Authority)
    $pin = ($CertificateSha256 -replace '[:\s]','').ToUpperInvariant()
    if ($pin -cnotmatch '\A[0-9A-F]{64}\z' -or $pin -eq ('0' * 64)) { throw '请同时提供网关证书的 SHA-256 指纹。' }
}
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "artifacts/110cn/$Target-$Version" }
$out = [IO.Path]::TrimEndingDirectorySeparator((Resolve-BuildPath $OutputDirectory))
if (Test-Path -LiteralPath $out) { throw "输出已存在，请另选新目录 $out" }
$parent = Split-Path -Parent $out
$name = '.build-' + [guid]::NewGuid().ToString('N')
$tmp = [IO.Path]::GetFullPath((Join-Path $parent $name))
if (Test-Path -LiteralPath $tmp) { throw '临时目录已被占用。' }
[IO.Directory]::CreateDirectory($tmp) | Out-Null
try {
    $dist = Join-Path $tmp 'dist'
    $prepared = Join-Path $tmp 'resources'
    $options = @{ OutputDirectory = $dist }
    if ($NuGetPackages) { $options.NuGetPackages = (Resolve-Path -LiteralPath $NuGetPackages).ProviderPath }
    if ($Target -eq 'Compile') {
        $options.CompileOnly = $true
    } else {
        if ($Download) {
            $Inputs = Join-Path $tmp $spec.archive
            $url = "https://github.com/likingsdee/110cn/releases/download/$($spec.release)/$($spec.archive)"
            Write-Host "下载构建素材 $url"
            Invoke-WebRequest -Uri $url -OutFile $Inputs -TimeoutSec 1800
        }
        if (!$Inputs) { $Inputs = Join-Path $PSScriptRoot $spec.archive }
        if (!(Test-Path -LiteralPath $Inputs)) { throw "找不到构建素材 $Inputs，请使用 -Download 或 -Inputs 指定素材 ZIP 或自备目录。" }
        $src = (Resolve-Path -LiteralPath $Inputs).ProviderPath
        $toolRoot = Join-Path $tmp 'tool'
        Invoke-BuildDotnet build (Join-Path $packer 'ClientPack110.csproj') -c Release -o $toolRoot --configfile (Join-Path $project 'NuGet.Offline.config') '-p:NuGetAudit=false'
        $tool = Join-Path $toolRoot 'ClientPack110.dll'
        $arguments = @($tool, 'prepare', $specPath, $src, $prepared, $Target)
        if ($DnfPath) { $arguments += (Resolve-Path -LiteralPath $DnfPath).ProviderPath }
        Invoke-BuildDotnet @arguments
        $options.PvfPath = Join-Path $prepared 'Script.pvf'
        if ($Target -eq 'Server') { $options.ServerOnly = $true }
        if ($Target -eq 'Client') { $options.LauncherOnly = $true }
        if ($Target -in 'All','Client') {
            $options.ClientAssets = Join-Path $prepared 'ClientAssets'
            if ($GatewayUrl) {
                $profile = Join-Path $tmp 'Launcher110Profile.cs'
                $lines = @(
                    'namespace DNF110.CloudLauncher;'
                    'internal static class Launcher110Profile'
                    '{'
                    ('    internal const string ServerUrl = ' + (ConvertTo-Json -InputObject $GatewayUrl -Compress -EscapeHandling EscapeNonAscii) + ';')
                    ('    internal const string CertificateSha256 = "' + $pin + '";')
                    ('    internal const string DirectoryName = "DNF110Group_' + $pin.Substring(0,12) + '";')
                    '}'
                )
                [IO.File]::WriteAllLines($profile, [string[]]$lines)
                $options.LauncherProfile = $profile
            }
        }
    }
    if ($Target -eq 'Prepare') {
        $dist = $prepared
    } else {
        & (Join-Path $project 'Build-110CN.ps1') @options | Out-Host
        if ($Target -in 'All','Client') {
            Invoke-BuildDotnet $tool pack $prepared $dist $Version $Target (Join-Path $packer 'PLAYER.txt')
        }
    }
    [IO.Directory]::Move($dist, $out)
    Write-Output $out
} finally {
    $dir = Get-Item -Force -LiteralPath $tmp -ErrorAction SilentlyContinue
    if ($dir -and $dir.FullName -eq $tmp -and $dir.Name -eq $name -and
        $dir.Parent.FullName -eq $parent -and !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
