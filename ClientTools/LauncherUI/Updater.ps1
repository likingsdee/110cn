[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Package,
    [Parameter(Mandatory = $true)][string]$Target,
    [int]$ProcessId = 0,
    [string]$Restart = '',
    [string]$Root = '',
    [string]$ServerVersion = ''
)
$ErrorActionPreference = 'Stop'

function Get-Full([string]$Path) { return [IO.Path]::GetFullPath($Path).TrimEnd('\','/') }
function Is-Preserved([string]$Relative) {
    $p = $Relative.Replace('\','/').TrimStart('/')
    return $p -eq 'runtime' -or $p.StartsWith('runtime/', [StringComparison]::OrdinalIgnoreCase) -or
        $p -eq 'Data/Pvf/Script.pvf' -or
        $p -eq 'config/local.json' -or $p -eq 'config/client.local.json' -or
        $p -eq 'Server/runtime' -or $p.StartsWith('Server/runtime/', [StringComparison]::OrdinalIgnoreCase) -or
        $p -eq 'Server/config/local.json' -or $p -eq 'Server/config/client.local.json' -or
        $p -eq 'Server/Data/Pvf/Script.pvf'
}
function Assert-SafeRelative([string]$Relative) {
    $p = $Relative.Replace('\','/').TrimStart('/')
    if (!$p -or $p.Contains("`0") -or $p -match '(^|/)\.\.?(/|$)' -or [IO.Path]::IsPathRooted($p)) { throw "更新包包含不安全路径：$Relative" }
}
function Start-Again {
    if (!$Restart) { return }
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $Restart
    $start.WorkingDirectory = $Root
    $start.UseShellExecute = $true
    if ($Root) { [void]$start.ArgumentList.Add('--root'); [void]$start.ArgumentList.Add($Root) }
    [Diagnostics.Process]::Start($start) | Out-Null
}

$targetRoot = Get-Full $Target
$packagePath = Get-Full $Package
$stage = Join-Path ([IO.Path]::GetTempPath()) ('S9A1-update-' + [guid]::NewGuid().ToString('N'))
$backup = Join-Path ([IO.Path]::GetTempPath()) ('S9A1-update-backup-' + [guid]::NewGuid().ToString('N'))
$moved = New-Object Collections.Generic.List[string]
try {
    if (!(Test-Path -LiteralPath $packagePath -PathType Leaf)) { throw "更新包不存在：$packagePath" }
    New-Item -ItemType Directory -Force -Path $stage, $backup | Out-Null
    if ($ProcessId -gt 0) {
        $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if ($process) { try { $process.WaitForExit(120000) | Out-Null } finally { $process.Dispose() } }
    }
    Expand-Archive -LiteralPath $packagePath -DestinationPath $stage -Force
    $payload = $stage
    $manifest = Get-ChildItem -LiteralPath $stage -Filter 'release-manifest.json' -File -Recurse | Select-Object -First 1
    if ($manifest) { $payload = $manifest.DirectoryName }
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File)
    if (!$files.Count) { throw '更新包为空。' }
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length).TrimStart('\','/')
        Assert-SafeRelative $relative
        if (Is-Preserved $relative) { continue }
        $destination = Join-Path $targetRoot $relative
        $destinationParent = Split-Path -Parent $destination
        New-Item -ItemType Directory -Force -Path $destinationParent | Out-Null
        if (Test-Path -LiteralPath $destination -PathType Leaf) {
            $backupPath = Join-Path $backup $relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $backupPath) | Out-Null
            Move-Item -LiteralPath $destination -Destination $backupPath -Force
            $moved.Add($relative)
        }
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
    }
    if ($ServerVersion) {
        $serverVersionPath = Join-Path $targetRoot 'runtime\server-version.json'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $serverVersionPath) | Out-Null
        @{ version = $ServerVersion; updatedAt = [DateTimeOffset]::UtcNow.ToString('O') } |
            ConvertTo-Json -Compress | Set-Content -LiteralPath $serverVersionPath -Encoding UTF8
    }
    Remove-Item -LiteralPath $packagePath -Force -ErrorAction SilentlyContinue
    Start-Again
} catch {
    foreach ($relative in $moved) {
        $destination = Join-Path $targetRoot $relative
        $backupPath = Join-Path $backup $relative
        if (Test-Path -LiteralPath $backupPath -PathType Leaf) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
            Copy-Item -LiteralPath $backupPath -Destination $destination -Force
        }
    }
    [Console]::Error.WriteLine('更新安装失败：' + $_.Exception.Message)
    exit 1
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
}
exit 0
