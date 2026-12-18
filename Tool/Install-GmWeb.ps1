[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$GmDirectory,
    [Parameter(Mandatory=$true)][string]$ServerRoot,
    [Parameter(Mandatory=$true)][string]$Dotnet,
    [ValidateRange(1024,65535)][int]$Port = 17871
)
$ErrorActionPreference = 'Stop'
$gm = [IO.Path]::GetFullPath($GmDirectory)
$server = [IO.Path]::GetFullPath($ServerRoot)
if (!(Test-Path -LiteralPath (Join-Path $gm 'wwwroot\index.html'))) { throw 'Select the existing Dfo GM directory.' }
if (!(Test-Path -LiteralPath (Join-Path $server 'artifacts\bin\Serve100.Host\release\GmWeb\index.html'))) { throw 'Build and deploy the S9A1 GM adapter first.' }
if (!(Test-Path -LiteralPath $Dotnet)) { throw 'The selected dotnet runtime does not exist.' }
$adapter = Join-Path $gm 'S9A1'
[IO.Directory]::CreateDirectory($adapter) | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Start-GmWeb.ps1') -Destination (Join-Path $adapter 'Start-GmWeb.ps1') -Force
$settings = @{ ServerRoot=$server; Assets=(Join-Path $gm 'wwwroot'); Dotnet=[IO.Path]::GetFullPath($Dotnet); Port=$Port }
[IO.File]::WriteAllText((Join-Path $adapter 'settings.json'),($settings | ConvertTo-Json),[Text.UTF8Encoding]::new($true))
$entry = Join-Path (Split-Path -Parent $gm) '启动GM.cmd'
if (Test-Path -LiteralPath $entry) { Copy-Item -LiteralPath $entry -Destination (Join-Path $adapter ('启动GM.original-'+[DateTime]::Now.ToString('yyyyMMdd-HHmmss')+'.cmd')) }
$script = Join-Path $adapter 'Start-GmWeb.ps1'
$body = '@echo off'+"`r`n"+'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "'+$script+'"'+"`r`n"+'if errorlevel 1 pause'+"`r`n"
[IO.File]::WriteAllText($entry,$body,[Text.Encoding]::Default)
Write-Output ('Installed S9A1 GM entry: '+$entry)
