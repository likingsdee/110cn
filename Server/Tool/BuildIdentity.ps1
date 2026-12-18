param(
    [Parameter(Mandatory=$true)][ValidateSet('Capture','Embed','Verify','Probe','Reuse')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$Root,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$SnapshotPath,
    [string]$SdkVersion,
    [string]$TargetFramework = 'net10.0',
    [string]$Configuration = 'Release',
    [switch]$CaptureFresh,
    [string]$RequestPath
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$taskPathComparison = if ($env:OS -eq 'Windows_NT') { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
$taskUtf8 = New-Object Text.UTF8Encoding($false)
function File-SystemPath([string]$Path) {
    $taskAbsolutePath = [IO.Path]::GetFullPath($Path)
    if ($env:OS -ne 'Windows_NT' -or $taskAbsolutePath.StartsWith('\\?\', [StringComparison]::Ordinal)) { return $taskAbsolutePath }
    # Windows PowerShell 5.1 uses .NET Framework file APIs. Give only those APIs
    # an extended absolute path; retain ordinary paths for Git and identity data.
    if ($taskAbsolutePath.StartsWith('\\', [StringComparison]::Ordinal)) { return '\\?\UNC\' + $taskAbsolutePath.Substring(2) }
    return '\\?\' + $taskAbsolutePath
}
function Write-Utf8([string]$Path, [string]$Value) {
    $taskPath = File-SystemPath $Path
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($taskPath)) | Out-Null
    [IO.File]::WriteAllText($taskPath, $Value, $taskUtf8)
}
function Write-Utf8IfChanged([string]$Path, [string]$Value) {
    $taskPath = File-SystemPath $Path
    if ([IO.File]::Exists($taskPath)) {
        $taskExisting = [IO.File]::ReadAllText($taskPath, $taskUtf8)
        if ([string]::Equals($taskExisting, $Value, [StringComparison]::Ordinal)) { return }
    }
    Write-Utf8 $Path $Value
}
function Git-Lines([string[]]$Arguments) {
    $taskInfo = New-Object Diagnostics.ProcessStartInfo
    $taskInfo.FileName = 'git'
    $taskInfo.Arguments = '-C "' + $taskRoot + '" -c core.quotepath=false -c status.relativePaths=false ' + (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $taskInfo.UseShellExecute = $false
    $taskInfo.CreateNoWindow = $true
    $taskInfo.RedirectStandardOutput = $true
    $taskInfo.RedirectStandardError = $true
    $taskInfo.StandardOutputEncoding = $taskUtf8
    $taskProcess = $null
    try {
        $taskProcess = [Diagnostics.Process]::Start($taskInfo)
    } catch {
        return @()
    }
    if ($null -eq $taskProcess) { return @() }
    try {
        $taskText = $taskProcess.StandardOutput.ReadToEnd()
        [void]$taskProcess.StandardError.ReadToEnd()
        $taskProcess.WaitForExit()
        if ($taskProcess.ExitCode -ne 0 -or $taskText.Length -eq 0) { return @() }
        return @($taskText.TrimEnd("`r","`n") -split '\r?\n')
    } finally { $taskProcess.Dispose() }
}
function Enumerate-NonGitSourcePaths([string]$RepoRelativeFramework) {
    $taskFound = New-Object 'Collections.Generic.List[string]'
    $taskExcludedDirs = @('bin','obj','artifacts','runtime','logs','.git','.vs','Work','dist','LocalTools','__pycache__')
    $taskStack = New-Object 'Collections.Generic.Stack[string]'
    $taskStack.Push((File-SystemPath $taskRoot))
    while ($taskStack.Count -gt 0) {
        $taskCurrent = $taskStack.Pop()
        foreach ($taskSub in [IO.Directory]::EnumerateDirectories($taskCurrent)) {
            $taskLeaf = [IO.Path]::GetFileName($taskSub)
            if ($taskLeaf -in $taskExcludedDirs) { continue }
            $taskStack.Push($taskSub)
        }
        foreach ($taskPath in [IO.Directory]::EnumerateFiles($taskCurrent)) {
            $taskNormalPath = $taskPath
            if ($taskNormalPath.StartsWith('\\?\UNC\')) { $taskNormalPath = '\\'+$taskNormalPath.Substring(8) }
            elseif ($taskNormalPath.StartsWith('\\?\')) { $taskNormalPath = $taskNormalPath.Substring(4) }
            $taskRelative = $taskNormalPath.Substring($taskRoot.Length+1).Replace('\','/')
            $taskFileName = [IO.Path]::GetFileName($taskRelative)
            if ($taskFileName -eq 'local.json' -or $taskFileName -like '*.local.json' -or $taskFileName -match '(?i)\.(pvf|npk|pcap|pcapng|dmp|dump|db|db3|sqlite|sqlite3)$') { continue }
            $taskFound.Add($taskRelative)
        }
    }
    if ($RepoRelativeFramework -ceq 'Server') {
        $taskParent = [IO.Directory]::GetParent($taskRoot)
        if ($null -ne $taskParent) {
            $taskImportDir = Join-Path $taskParent.FullName 'Tool/LegacySqliteImport/PublishedSqlite'
            if ([IO.Directory]::Exists((File-SystemPath $taskImportDir))) {
                foreach ($taskPath in [IO.Directory]::EnumerateFiles((File-SystemPath $taskImportDir),'*',[IO.SearchOption]::TopDirectoryOnly)) {
                    $taskFound.Add('../Tool/LegacySqliteImport/PublishedSqlite/' + [IO.Path]::GetFileName($taskPath))
                }
            }
        }
    }
    $taskArray = $taskFound.ToArray()
    [Array]::Sort($taskArray, [StringComparer]::Ordinal)
    return ,$taskArray
}
function Source-State {
    $taskGitRoot = @(Git-Lines @('rev-parse','--show-toplevel'))
    $taskHasGitRepo = ($taskGitRoot.Count -eq 1)
    if ($taskHasGitRepo) {
        $taskPrefix = @(Git-Lines @('rev-parse','--show-prefix'))
        $taskRepoRelativeFramework = $(if ($taskPrefix.Count -eq 1 -and $taskPrefix[0].Length -ne 0) { $taskPrefix[0].TrimEnd('/') } else { '.' })
        $taskScope = @('.')
        $taskImportPath = [IO.Path]::GetFullPath((Join-Path $taskGitRoot[0] 'Tool/LegacySqliteImport/PublishedSqlite'))
        if ($taskRepoRelativeFramework -ceq 'Server') {
            # The regression project links the published offline migration chain.
            $taskScope += '../Tool/LegacySqliteImport/PublishedSqlite'
        }
        [string[]]$taskPaths = @(Git-Lines (@('ls-files','--cached','--others','--exclude-standard','--') + $taskScope))
        if ($taskPaths.Count -eq 0) {
            # Archive extracted inside an ignored directory of an unrelated parent Git repo.
            $taskHasGitRepo = $false
        } else {
            [Array]::Sort($taskPaths, [StringComparer]::Ordinal)
        }
    }
    if (-not $taskHasGitRepo) {
        # Fallback for source archives (e.g. GitHub Download ZIP) or hosts without Git installed.
        $taskLeaf = [IO.Path]::GetFileName($taskRoot)
        $taskRepoRelativeFramework = $(if ([string]::IsNullOrEmpty($taskLeaf)) { '.' } else { $taskLeaf })
        $taskParent = [IO.Directory]::GetParent($taskRoot)
        $taskImportPath = if ($null -ne $taskParent) { [IO.Path]::GetFullPath((Join-Path $taskParent.FullName 'Tool/LegacySqliteImport/PublishedSqlite')) } else { '' }
        [string[]]$taskPaths = Enumerate-NonGitSourcePaths $taskRepoRelativeFramework
    }
    $taskRecords = New-Object 'Collections.Generic.List[object]' ($taskPaths.Count)
    $taskManifest = New-Object Text.StringBuilder
    $taskHash = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($taskRelative in $taskPaths) {
            $taskAbsolute = Join-Path $taskRoot $taskRelative
            $taskResolved = [IO.Path]::GetFullPath($taskAbsolute)
            $taskInFramework = $taskResolved.StartsWith($taskRoot + [IO.Path]::DirectorySeparatorChar, $taskPathComparison)
            $taskInLinkedImport = $taskRepoRelativeFramework -ceq 'Server' -and
                ![string]::IsNullOrEmpty($taskImportPath) -and
                $taskResolved.StartsWith($taskImportPath + [IO.Path]::DirectorySeparatorChar, $taskPathComparison)
            if (!$taskInFramework -and !$taskInLinkedImport) {
                throw "Git returned a source path outside the framework scope: $taskRelative"
            }
            $taskNormalizedPath = $taskRelative.Replace('\','/')
            $taskEntry = Read-CachedFileDigest $taskResolved
            if (-not $taskEntry.Exists) {
                $taskRecords.Add([ordered]@{ Path=$taskNormalizedPath; Exists=$false; Bytes=0; Sha256=$null })
                [void]$taskManifest.Append($taskNormalizedPath).Append("`n<DELETED>`n")
                continue
            }
            $taskRecords.Add([ordered]@{ Path=$taskNormalizedPath; Exists=$true; Bytes=$taskEntry.Bytes; Sha256=$taskEntry.Sha256 })
            [void]$taskManifest.Append($taskNormalizedPath).Append("`n").Append($taskEntry.Sha256).Append("`n")
        }
        $taskDigest = [BitConverter]::ToString($taskHash.ComputeHash($taskUtf8.GetBytes($taskManifest.ToString()))).Replace('-','')
    } finally { $taskHash.Dispose() }
    if ($taskHasGitRepo) {
        $taskCommit = @(Git-Lines @('rev-parse','--verify','HEAD'))
        $taskTree = @(Git-Lines @('rev-parse','--verify','HEAD^{tree}'))
        $taskStatus = @(Git-Lines @('status','--porcelain=v1','--untracked-files=normal'))
        $taskFrameworkStatus = @(Git-Lines (@('status','--porcelain=v1','--untracked-files=all','--') + $taskScope))
        $taskRepoDirty = ($taskCommit.Count -ne 1 -or $taskStatus.Count -ne 0)
        $taskFrameworkDirty = ($taskFrameworkStatus.Count -ne 0)
    } else {
        $taskCommit = @()
        $taskTree = @()
        $taskStatus = @()
        $taskFrameworkStatus = @()
        $taskRepoDirty = $true
        $taskFrameworkDirty = $true
    }
    return [ordered]@{
        SourceCommit= $(if ($taskCommit.Count -eq 1) { $taskCommit[0] } else { $null })
        SourceTree= $(if ($taskTree.Count -eq 1) { $taskTree[0] } else { $null })
        RepoRelativeFramework=$taskRepoRelativeFramework
        RepoDirty=$taskRepoDirty
        FrameworkDirty=$taskFrameworkDirty
        Dirty=$taskRepoDirty
        GitStatus=$taskStatus
        FrameworkGitStatus=$taskFrameworkStatus
        SourceDigest=$taskDigest
        SourceFileCount=$taskRecords.Count
        SourceFiles=$taskRecords
    }
}
$taskStringComparer = if ($env:OS -eq 'Windows_NT') { [StringComparer]::OrdinalIgnoreCase } else { [StringComparer]::Ordinal }
$script:FileHashCache = New-Object 'Collections.Generic.Dictionary[string,object]' ($taskStringComparer)
$script:SharedSha256 = [Security.Cryptography.SHA256]::Create()
function Read-CachedFileDigest([string]$NormalPath) {
    $taskCached = $null
    if ($script:FileHashCache.TryGetValue($NormalPath, [ref]$taskCached)) { return $taskCached }
    $taskPath = File-SystemPath $NormalPath
    if (![IO.File]::Exists($taskPath)) {
        $taskEntry = @{ Exists=$false; Bytes=0L; Sha256=$null }
        $script:FileHashCache[$NormalPath] = $taskEntry
        return $taskEntry
    }
    $taskStream = [IO.File]::OpenRead($taskPath)
    try {
        $taskEntry = @{
            Exists=$true
            Bytes=$taskStream.Length
            Sha256=[BitConverter]::ToString($script:SharedSha256.ComputeHash($taskStream)).Replace('-','')
        }
    } finally { $taskStream.Dispose() }
    $script:FileHashCache[$NormalPath] = $taskEntry
    return $taskEntry
}
function File-Record([string]$Relative, [string]$Absolute) {
    $taskResolved = [IO.Path]::GetFullPath($Absolute)
    $taskEntry = Read-CachedFileDigest $taskResolved
    return [ordered]@{Path=$Relative; Exists=$taskEntry.Exists; Bytes=$taskEntry.Bytes; Sha256=$taskEntry.Sha256}
}
function Records-Digest($Records) {
    $taskManifest = ($Records | ForEach-Object { $_.Path+"`n"+$_.Exists+"`n"+$_.Bytes+"`n"+$_.Sha256+"`n" }) -join ''
    $taskAlgorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($taskAlgorithm.ComputeHash($taskUtf8.GetBytes($taskManifest))).Replace('-','') }
    finally { $taskAlgorithm.Dispose() }
}
function Build-Inputs {
    # Git's framework manifest remains the original schema-2 boundary. Also
    # inspect physical compile directories so ignored source/content cannot be
    # changed unnoticed, and include inherited SDK/NuGet/MSBuild settings.
    $taskPaths = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($taskDirectory in @('src','tests')) {
        $taskDirectoryPath = Join-Path $taskRoot $taskDirectory
        if (![IO.Directory]::Exists($taskDirectoryPath)) { continue }
        foreach ($taskPath in [IO.Directory]::EnumerateFiles((File-SystemPath $taskDirectoryPath),'*',[IO.SearchOption]::AllDirectories)) {
            $taskNormalPath = $taskPath
            if ($taskNormalPath.StartsWith('\\?\UNC\')) { $taskNormalPath = '\\'+$taskNormalPath.Substring(8) }
            elseif ($taskNormalPath.StartsWith('\\?\')) { $taskNormalPath = $taskNormalPath.Substring(4) }
            $taskRelative = $taskNormalPath.Substring($taskRoot.Length+1).Replace('\','/')
            if ($taskRelative -match '(^|/)(bin|obj|artifacts)(/|$)') { continue }
            $taskPaths[$taskRelative] = $taskNormalPath
        }
    }
    $taskAncestor = $taskRoot
    $taskDepth = 0
    while ($taskAncestor) {
        foreach ($taskName in @('global.json','NuGet.Config','nuget.config','Directory.Build.props','Directory.Build.targets','Directory.Build.rsp','Directory.Packages.props','Directory.Packages.targets','.editorconfig')) {
            $taskRelative = ('../' * $taskDepth) + $taskName
            $taskPaths[$taskRelative] = Join-Path $taskAncestor $taskName
        }
        $taskParent = [IO.Directory]::GetParent($taskAncestor)
        $taskAncestor = if ($null -eq $taskParent) { $null } else { $taskParent.FullName }
        $taskDepth++
    }
    $taskRecords = @($taskPaths.Keys | Sort-Object -CaseSensitive | ForEach-Object { File-Record $_ $taskPaths[$_] })
    return [ordered]@{Digest=(Records-Digest $taskRecords); Files=$taskRecords}
}
function Artifact-State([string]$BuildConfiguration) {
    $taskRecords = New-Object 'Collections.Generic.List[object]'
    foreach ($taskProject in @('Serve100.Tests','Serve100.Host')) {
        $taskDirectory = Join-Path $taskRoot ('artifacts/bin/'+$taskProject+'/'+$BuildConfiguration.ToLowerInvariant())
        if (![IO.Directory]::Exists($taskDirectory)) { throw "Build artifact directory missing: $taskProject" }
        $taskRequired = @('Serve100.Host.dll','Serve100.Protocol.dll','Serve100.Game.dll','Serve100.Infrastructure.dll',
            'Serve100.Host.deps.json','Serve100.Host.runtimeconfig.json')
        if ($taskProject -eq 'Serve100.Tests') { $taskRequired += @('Serve100.Tests.dll','Serve100.Tests.deps.json','Serve100.Tests.runtimeconfig.json') }
        foreach ($taskName in $taskRequired) {
            if (![IO.File]::Exists((File-SystemPath (Join-Path $taskDirectory $taskName)))) { throw "Required build artifact missing: $taskProject/$taskName" }
        }
        foreach ($taskFile in Get-ChildItem -LiteralPath $taskDirectory -File -Recurse | Sort-Object FullName) {
            $taskRelative = $taskFile.FullName.Substring($taskRoot.Length+1).Replace('\','/')
            if ($taskFile.Name -eq 'build-verified.json' -or $taskFile.Name -like 'execution-receipt*.json') { continue }
            $taskRecords.Add((File-Record $taskRelative $taskFile.FullName))
        }
    }
    return [ordered]@{Digest=(Records-Digest $taskRecords); Files=$taskRecords}
}
function Capture-Identity([string]$Path, [string]$Boundary, [switch]$ReuseIfMatching) {
    $taskState = Source-State
    $taskInputs = Build-Inputs
    if ([string]::IsNullOrEmpty($SdkVersion)) {
        $SdkVersion = @(& dotnet --version)[0]
        if ($LASTEXITCODE -ne 0) { throw 'Cannot determine .NET SDK version.' }
    }
    if ($ReuseIfMatching -and [IO.File]::Exists((File-SystemPath $Path))) {
        try {
            $taskPrevious = [IO.File]::ReadAllText((File-SystemPath $Path)) | ConvertFrom-Json
            if ($taskPrevious.SchemaVersion -eq 2 -and
                $taskPrevious.SourceBoundary -eq $Boundary -and
                $taskPrevious.SourceCommit -eq $taskState.SourceCommit -and
                $taskPrevious.SourceTree -eq $taskState.SourceTree -and
                $taskPrevious.RepoRelativeFramework -eq $taskState.RepoRelativeFramework -and
                $taskPrevious.RepoDirty -eq $taskState.RepoDirty -and
                $taskPrevious.FrameworkDirty -eq $taskState.FrameworkDirty -and
                $taskPrevious.SourceDigest -eq $taskState.SourceDigest -and
                $taskPrevious.SdkVersion -eq $SdkVersion -and
                $taskPrevious.TargetFramework -eq $TargetFramework -and
                $taskPrevious.Configuration -eq $Configuration -and
                $taskPrevious.BuildInputs -and
                $taskPrevious.BuildInputs.Digest -eq $taskInputs.Digest) {
                return
            }
        } catch { }
    }
    $taskIdentity = [ordered]@{
        SchemaVersion=2
        BuildId=[Guid]::NewGuid().ToString('N')
        CapturedAtUtc=[DateTimeOffset]::UtcNow.ToString('o')
        SourceBoundary=$Boundary
        SourceCommit=$taskState.SourceCommit
        SourceTree=$taskState.SourceTree
        RepoRelativeFramework=$taskState.RepoRelativeFramework
        RepoDirty=$taskState.RepoDirty
        FrameworkDirty=$taskState.FrameworkDirty
        Dirty=$taskState.Dirty
        GitStatus=$taskState.GitStatus
        FrameworkGitStatus=$taskState.FrameworkGitStatus
        SourceDigestScope='FrameworkFiles'
        SourceDigest=$taskState.SourceDigest
        SourceFileCount=$taskState.SourceFileCount
        SdkVersion=$SdkVersion
        TargetFramework=$TargetFramework
        Configuration=$Configuration
        SourceFiles=$taskState.SourceFiles
        BuildInputs=$taskInputs
    }
    Write-Utf8 $Path ($taskIdentity | ConvertTo-Json -Depth 8)
}
function Assert-Frozen($Identity, $Current) {
    if ($Identity.SchemaVersion -ne 2) { throw 'Build identity schema changed; rebuild with the current tool.' }
    if ($Identity.SourceCommit -ne $Current.SourceCommit -or $Identity.SourceTree -ne $Current.SourceTree) {
        throw 'Repository commit identity changed during compilation. Rebuild from a stable commit.'
    }
    if ($Identity.RepoRelativeFramework -ne $Current.RepoRelativeFramework -or $Identity.SourceDigest -ne $Current.SourceDigest -or $Identity.FrameworkDirty -ne $Current.FrameworkDirty) {
        throw 'Framework source changed during compilation. Discard this build and rebuild.'
    }
    if ($Identity.RepoDirty -ne $Current.RepoDirty) {
        throw 'Repository dirty state changed during compilation; the captured repository status is no longer accurate. Rebuild.'
    }
    if ($Identity.BuildInputs -and $Identity.BuildInputs.Digest -ne (Build-Inputs).Digest) {
        throw 'Compilation inputs changed during compilation. Discard this build and rebuild.'
    }
}
try {
    if ($Mode -eq 'Capture') {
        Capture-Identity $Output 'FrozenBeforeSolutionBuild'
    } elseif ($Mode -eq 'Embed') {
        if ($CaptureFresh) {
            Capture-Identity $SnapshotPath 'CapturedBeforeTestCompilation' -ReuseIfMatching
            $taskJson = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath))
            $taskIdentity = $taskJson | ConvertFrom-Json
        } else {
            $taskJson = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath))
            $taskIdentity = $taskJson | ConvertFrom-Json
            $taskCurrent = Source-State
            Assert-Frozen $taskIdentity $taskCurrent
        }
        if ($taskIdentity.SdkVersion -ne $SdkVersion -or $taskIdentity.TargetFramework -ne $TargetFramework -or $taskIdentity.Configuration -ne $Configuration) {
            throw 'Captured SDK/framework/configuration does not match the test compiler.'
        }
        $taskCode = 'namespace Serve100.Tests; internal static class CompiledBuildIdentity { internal const string Json = @"' + $taskJson.Replace('"','""') + '"; }'
        Write-Utf8IfChanged $Output $taskCode
    } elseif ($Mode -eq 'Verify') {
        $taskIdentity = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath)) | ConvertFrom-Json
        $taskCurrent = Source-State
        Assert-Frozen $taskIdentity $taskCurrent
        $taskReceipt = [ordered]@{ SchemaVersion=2; BuildId=$taskIdentity.BuildId; SourceDigest=$taskIdentity.SourceDigest; SourceCommit=$taskIdentity.SourceCommit; SourceTree=$taskIdentity.SourceTree; RepoRelativeFramework=$taskIdentity.RepoRelativeFramework; RepoDirty=$taskIdentity.RepoDirty; FrameworkDirty=$taskIdentity.FrameworkDirty; Dirty=$taskIdentity.Dirty; RepositoryCommitVerified=$true; FrameworkSourceVerified=$true; VerifiedAfterBuild=$true; VerifiedAtUtc=[DateTimeOffset]::UtcNow.ToString('o') }
        # Synthetic Source-State fixtures have no actual solution artifacts;
        # real builds record every delivered output, including native/runtime
        # dependencies and fixtures, rather than just the five main DLLs.
        if ([IO.File]::Exists((File-SystemPath (Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$taskIdentity.Configuration.ToLowerInvariant()+'/Serve100.Tests.dll'))))) {
            $taskReceipt.Artifacts = Artifact-State $taskIdentity.Configuration
        }
        Write-Utf8 $Output ($taskReceipt | ConvertTo-Json -Depth 8)
    } else {
        $taskIdentity = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath)) | ConvertFrom-Json
        if ($taskIdentity.SchemaVersion -ne 2 -or !$taskIdentity.BuildInputs) { throw 'Build reuse metadata missing; a fresh build is required.' }
        if ([string]::IsNullOrEmpty($SdkVersion)) {
            $SdkVersion = @(& dotnet --version)[0]
            if ($LASTEXITCODE -ne 0) { throw 'Cannot determine .NET SDK version.' }
        }
        $taskCurrent = Source-State
        if ($taskIdentity.SourceDigest -ne $taskCurrent.SourceDigest -or $taskIdentity.RepoRelativeFramework -ne $taskCurrent.RepoRelativeFramework) {
            throw 'Framework source differs from the existing build.'
        }
        if ($taskIdentity.SdkVersion -ne $SdkVersion -or $taskIdentity.TargetFramework -ne $TargetFramework -or $taskIdentity.Configuration -ne $Configuration -or $taskIdentity.BuildInputs.Digest -ne (Build-Inputs).Digest) {
            throw 'SDK, configuration or compilation inputs differ from the existing build.'
        }
        $taskVerifiedPath = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$Configuration.ToLowerInvariant()+'/build-verified.json')
        $taskVerified = [IO.File]::ReadAllText((File-SystemPath $taskVerifiedPath)) | ConvertFrom-Json
        if ($taskVerified.SchemaVersion -ne 2 -or !$taskVerified.VerifiedAfterBuild -or !$taskVerified.RepositoryCommitVerified -or !$taskVerified.FrameworkSourceVerified -or !$taskVerified.Artifacts) {
            throw 'Build artifact verification receipt missing; rebuild.'
        }
        foreach ($taskProperty in @('BuildId','SourceDigest','SourceCommit','SourceTree','RepoRelativeFramework','RepoDirty','FrameworkDirty')) {
            if ($taskIdentity.$taskProperty -ne $taskVerified.$taskProperty) { throw 'Build verification receipt does not match the captured compilation identity.' }
        }
        $taskArtifacts = Artifact-State $Configuration
        if ($taskVerified.Artifacts.Digest -ne (Records-Digest $taskVerified.Artifacts.Files) -or $taskVerified.Artifacts.Digest -ne $taskArtifacts.Digest) {
            throw 'Build artifacts are missing, modified or corrupt; rebuild.'
        }
        $taskRequest = if ($RequestPath) { [IO.File]::ReadAllText((File-SystemPath $RequestPath)) | ConvertFrom-Json } else { $null }
        $taskExecution = [ordered]@{
            SchemaVersion=1; RequestedAtUtc=[DateTimeOffset]::UtcNow.ToString('o'); BuildReused=($Mode -eq 'Reuse')
            BuildId=$taskIdentity.BuildId; CompiledSourceCommit=$taskIdentity.SourceCommit; CompiledSourceTree=$taskIdentity.SourceTree
            RequestedSourceCommit=$taskCurrent.SourceCommit; RequestedSourceTree=$taskCurrent.SourceTree
            SourceDigest=$taskCurrent.SourceDigest; SdkVersion=$SdkVersion; TargetFramework=$TargetFramework; Configuration=$Configuration
            CompilationInputsVerified=$true; ArtifactsVerified=$true; ArtifactDigest=$taskArtifacts.Digest; Request=$taskRequest
        }
        Write-Utf8 $Output ($taskExecution | ConvertTo-Json -Depth 8)
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
} finally {
    if ($null -ne $script:SharedSha256) { $script:SharedSha256.Dispose() }
}
