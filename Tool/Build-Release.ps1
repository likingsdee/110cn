[CmdletBinding()]
param(
    [string]$Root = '',
    [ValidateSet('win-x64')][string]$Rid = 'win-x64',
    [string]$Output = '',
    [string]$PluginCompiler = $env:QUICKTEST100_COMPILER
)
$ErrorActionPreference = 'Stop'
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
. (Join-Path $PSScriptRoot 'Build-LocalCandidate.ps1') -Root $Root
$releaseExit = 1
$releaseCandidate = $null
$releaseRun = $null
$releaseUsedWorktree = $false
try {
    $releaseSource = Get-LocalCandidateSourceState $Root
    $releaseRoot = $releaseSource.Root
    $PluginCompiler = & (Join-Path $releaseRoot 'Tool/Publish-QuickTest.ps1') -Root $releaseRoot -Compiler $PluginCompiler -ResolveOnly
    $releaseName = 'Server100-' + $Rid + '-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff')
    if (!$Output) { $Output = Join-Path $releaseRoot ('dist/' + $releaseName) }
    elseif (![IO.Path]::IsPathRooted($Output)) { $Output = Join-Path $releaseRoot $Output }
    $releaseOutput = [IO.Path]::GetFullPath($Output).TrimEnd('\','/')
    $releaseDist = Get-LocalCandidateChildPath $releaseRoot 'dist'
    Assert-LocalCandidateNoReparse $releaseDist $releaseOutput
    if (!$releaseOutput.StartsWith($releaseDist + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Release output must be a new directory below this repository/dist.'
    }
    foreach ($path in @($releaseOutput, ($releaseOutput + '.zip'), ($releaseOutput + '.zip.sha256'))) {
        if (Test-Path -LiteralPath $path) { throw ('Release output already exists; it will not be overwritten: ' + $path) }
    }
    $releasePvf = Get-LocalCandidateChildPath $releaseRoot 'Server/Data/Pvf/Script.pvf'
    if (![IO.File]::Exists($releasePvf) -or (Get-Item -LiteralPath $releasePvf).Length -eq 0) {
        throw 'Supply the matching nonempty Server/Data/Pvf/Script.pvf before building a release.'
    }
    $releaseRun = Get-LocalCandidateChildPath $releaseRoot ('Work/ReleaseBuilds/' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($releaseRun) | Out-Null
    $releaseCandidate = Get-LocalCandidateChildPath $releaseRun 'source'
    if ($releaseSource.HasGitRepo) {
        [void](Invoke-LocalCandidateGit $releaseRoot @('worktree','add','--detach',$releaseCandidate,$releaseSource.SourceCommit))
        $releaseUsedWorktree = $true
    } else {
        [IO.Directory]::CreateDirectory($releaseCandidate) | Out-Null
    }
    $releaseSource = Copy-LocalCandidateSource $releaseSource $releaseCandidate
    $releaseSnapshot = Get-LocalCandidateSourceState $releaseCandidate
    [IO.File]::WriteAllText((Join-Path $releaseRun 'source-snapshot.json'),
        ($releaseSource | ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    # Source snapshot excludes ignored local configuration, databases and binaries.
    # The one required local input is copied explicitly, never linked for writing.
    Copy-Item -LiteralPath $releasePvf -Destination (Join-Path $releaseCandidate 'Server/Data/Pvf/Script.pvf')
    $releaseStaging = Join-Path $releaseCandidate ('dist/' + [IO.Path]::GetFileName($releaseOutput))
    $releaseShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    Write-Host '正在隔离目录构建 Windows x64 Release 并压缩，请稍候。不会启动或关闭游戏及服务端。'
    Write-Host ('构建日志目录：' + $releaseRun)
    $releaseBuild = Invoke-LocalCandidateNative $releaseShell @('-NoProfile','-ExecutionPolicy','Bypass','-File',
        (Join-Path $releaseCandidate 'Tool/Publish-Original.ps1'),'-Root',$releaseCandidate,'-Rid',$Rid,'-Output',$releaseStaging,'-PluginCompiler',$PluginCompiler) $releaseCandidate
    [IO.File]::WriteAllText((Join-Path $releaseRun 'build.stdout.log'),$releaseBuild.Stdout,[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $releaseRun 'build.stderr.log'),$releaseBuild.Stderr,[Text.UTF8Encoding]::new($false))
    if ($releaseBuild.Stdout) { Write-Host $releaseBuild.Stdout.TrimEnd("`r","`n") }
    if ($releaseBuild.ExitCode -ne 0) { throw ('Release build failed (exit=' + $releaseBuild.ExitCode + '). ' + $releaseBuild.Stderr) }
    Assert-LocalCandidateSourceFrozen $releaseSnapshot
    foreach ($path in @($releaseStaging, ($releaseStaging + '.zip'), ($releaseStaging + '.zip.sha256'))) {
        if (!(Test-Path -LiteralPath $path)) { throw ('Publish did not produce the complete release: ' + $path) }
    }
    $releaseHash = Get-LocalCandidateFileHash ($releaseStaging + '.zip')
    $releaseChecksum = [IO.File]::ReadAllText($releaseStaging + '.zip.sha256').Split(' ')[0]
    if ($releaseHash -ne $releaseChecksum) { throw 'Release ZIP checksum verification failed.' }
    Assert-LocalCandidateNoReparse $releaseRoot $releaseOutput
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($releaseOutput)) | Out-Null
    # Non-overwriting moves: a failed/repeated build cannot replace an older ZIP.
    [IO.Directory]::Move($releaseStaging,$releaseOutput)
    [IO.File]::Move(($releaseStaging + '.zip.sha256'),($releaseOutput + '.zip.sha256'))
    [IO.File]::Move(($releaseStaging + '.zip'),($releaseOutput + '.zip'))
    Write-Host ('Release 已生成：' + $releaseOutput + '.zip')
    Write-Host ('SHA256：' + $releaseHash)
    $releaseExit = 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    if ($releaseRun) { [IO.File]::WriteAllText((Join-Path $releaseRun 'failure.txt'),($_ | Out-String),[Text.UTF8Encoding]::new($false)) }
} finally {
    if ($releaseCandidate -and (Test-Path -LiteralPath $releaseCandidate)) {
        try {
            Assert-LocalCandidateNoReparse $releaseRun $releaseCandidate
            if ($releaseUsedWorktree) {
                [void](Invoke-LocalCandidateGit $releaseRoot @('worktree','remove','--force',$releaseCandidate))
            } else {
                [IO.Directory]::Delete($releaseCandidate, $true)
            }
        } catch {
            [Console]::Error.WriteLine('Release temporary worktree cleanup failed: ' + $_.Exception.Message)
            $releaseExit = 1
        }
    }
}
exit $releaseExit
