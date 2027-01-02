#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Cli,
    [Parameter(Mandatory)][string]$Client,
    [Parameter(Mandatory)][string]$Animation,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
function Assert-FileHash([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "文件版本不匹配 $Path"
    }
}
$source = Join-Path $Client 'Script.pvf'
Assert-FileHash $source '52041B2650BFD1D10E47D8EB529B521FF8F60FDAA2C4C17BAE945470F3F35896'
Assert-FileHash $Animation '586BF57E018A2C0DFF2846F5B3F2F15F6B0384DF5663C4FE0CE36D322A32BF38'
if (Test-Path -LiteralPath $OutputDirectory) { throw '请指定尚不存在的输出目录' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$archivePath = 'character/mage/animation/precencia/chasersexplosion.ani'
$previous = $env:PVF_PATH
try {
    $env:PVF_PATH = (Resolve-Path -LiteralPath $source).Path
    dotnet $Cli write $archivePath $Animation $out
    if ($LASTEXITCODE -ne 0) { throw '动画写入失败，请勿部署输出' }
    Assert-FileHash (Join-Path $out 'Script.pvf') '787351153268ACD06B1EA41E965522DC58C0133A3510ECFD8E85D079EEE1D737'
    Assert-FileHash (Join-Path $out 'sk.dat') (Get-FileHash -LiteralPath (Join-Path $Client 'sk.dat')).Hash
} finally {
    $env:PVF_PATH = $previous
}
