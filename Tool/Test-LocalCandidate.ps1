[CmdletBinding()]
param([string]$Root = '')
$ErrorActionPreference = 'Stop'
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
$Root = [IO.Path]::GetFullPath($Root)
. (Join-Path $Root 'Tool/Build-LocalCandidate.ps1')
$shell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$run = Join-Path $Root ('Work/CandidateSnapshotTests/' + [Guid]::NewGuid().ToString('N'))
$fixture = Join-Path $run 'repository'
$utf8 = New-Object Text.UTF8Encoding($true)
$passed = 0
function Write-Fixture([string]$Relative, [string]$Text) {
    $path = Join-Path $fixture $Relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, $Text, $utf8)
}
function Assert-Fixture([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Invoke-Fixture([string]$Scenario, [bool]$Success, [string]$ExpectedError = '', [string]$ExpectedSourceDigest = '') {
    $env:S9A1_CANDIDATE_FIXTURE_SCENARIO = $Scenario
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        (Join-Path $Root 'Tool/Build-LocalCandidate.ps1'), '-Root', $fixture)
    if ($ExpectedSourceDigest) { $arguments += @('-ExpectedSourceDigest', $ExpectedSourceDigest) }
    $result = Invoke-LocalCandidateNative $shell $arguments $fixture
    [IO.File]::WriteAllText((Join-Path $run ($Scenario + '.stdout.log')), $result.Stdout, $utf8)
    [IO.File]::WriteAllText((Join-Path $run ($Scenario + '.stderr.log')), $result.Stderr, $utf8)
    Assert-Fixture (($result.ExitCode -eq 0) -eq $Success) ($Scenario + ': unexpected exit=' + $result.ExitCode + '; ' + $result.Stderr)
    if ($ExpectedError) { Assert-Fixture ($result.Stderr.Contains($ExpectedError)) ($Scenario + ': wrong refusal: ' + $result.Stderr) }
}
$oldRoot = $env:S9A1_CANDIDATE_FIXTURE_ROOT
$oldScenario = $env:S9A1_CANDIDATE_FIXTURE_SCENARIO
$oldConnection = $env:S9A1_CANDIDATE_TEST_CONNECTION
try {
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    [void](Invoke-LocalCandidateGit $fixture @('init', '-q'))
    Write-Fixture '.gitignore' "Work/`nServer/artifacts/`nServer/runtime/`nServer/config/local.json`nServer/Data/Pvf/Script.pvf`n"
    Write-Fixture 'README.md' 'initial documentation'
    Write-Fixture 'Server/src/example.cs' 'initial source'
    Write-Fixture 'Server/config/server.json' '{}'
    Write-Fixture 'Server/config/local.json' '{}'
    Write-Fixture 'Server/Data/resource-manifest.json' '{}'
    Write-Fixture 'Server/Data/Pvf/Script.pvf' 'synthetic resource, not a real PVF'
    Write-Fixture 'Tool/Build-Source.ps1' @'
param([string]$Mode)
$ErrorActionPreference = 'Stop'
$candidate = Split-Path -Parent $PSScriptRoot
$main = $env:S9A1_CANDIDATE_FIXTURE_ROOT
$scenario = $env:S9A1_CANDIDATE_FIXTURE_SCENARIO
$output = Join-Path $candidate 'Server/artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
[IO.File]::WriteAllText($output, [IO.File]::ReadAllText((Join-Path $candidate 'Server/src/example.cs')))
switch ($scenario) {
    'SourceChange' {
        [IO.File]::WriteAllText((Join-Path $main 'Server/src/example.cs'), 'later source')
        [IO.File]::WriteAllText((Join-Path $main 'README.md'), 'later documentation')
    }
    'GuardedSourceChange' { [IO.File]::WriteAllText((Join-Path $main 'Server/src/example.cs'), 'different guarded source') }
    'CandidateChange' { [IO.File]::WriteAllText((Join-Path $candidate 'Server/src/example.cs'), 'tampered candidate') }
    'CandidateAdded' { [IO.File]::WriteAllText((Join-Path $candidate 'Server/src/added.cs'), 'unexpected source') }
    'ConfigChange' { [IO.File]::WriteAllText((Join-Path $main 'Server/config/server.json'), '{"Changed":true}') }
    'LocalConfigChange' { [IO.File]::WriteAllText((Join-Path $main 'Server/config/local.json'), '{"Changed":true}') }
    'ResourceChange' { [IO.File]::WriteAllText((Join-Path $main 'Server/Data/Pvf/Script.pvf'), 'different synthetic resource') }
}
Write-Output ('Synthetic compilation: ' + $Mode)
'@
    [void](Invoke-LocalCandidateGit $fixture @('add', '.'))
    [void](Invoke-LocalCandidateGit $fixture @('-c', 'user.name=Candidate Snapshot Test', '-c', 'user.email=candidate@example.invalid', 'commit', '-qm', 'synthetic fixture'))
    Assert-Fixture ((Get-LocalServerBuildDigest $fixture) -eq (Get-LocalServerBuildDigest $fixture (Get-LocalCandidateSourceState $fixture))) 'Scoped reuse fingerprint differs from the full candidate fingerprint'
    $frozen = Get-LocalCandidateSourceState $fixture
    [void](Invoke-LocalCandidateGit $fixture @('-c', 'user.name=Candidate Snapshot Test', '-c', 'user.email=candidate@example.invalid', 'commit', '--allow-empty', '-qm', 'metadata only'))
    Assert-LocalCandidateSourceFrozen $frozen
    $passed++; Write-Output 'PASS: HEAD-only changes preserve identical source'
    $env:S9A1_CANDIDATE_FIXTURE_ROOT = $fixture
    $initial = Get-LocalCandidateSourceState $fixture
    Invoke-Fixture 'SourceChange' $true
    $hostFile = Join-Path $fixture 'Server/artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
    $receiptFile = Join-Path $fixture 'Server/runtime/installed-source.json'
    $receipt = [IO.File]::ReadAllText($receiptFile) | ConvertFrom-Json
    Assert-Fixture ([IO.File]::ReadAllText($hostFile) -ceq 'initial source') 'Installed artifacts did not use the frozen snapshot'
    Assert-Fixture ($receipt.SourceDigest -ceq $initial.SourceDigest) 'Installed receipt lost the original source identity'
    Assert-Fixture ((Get-LocalCandidateSourceState $fixture).SourceDigest -cne $receipt.SourceDigest) 'Concurrent source change was not exercised'
    $snapshotFiles = @(Get-ChildItem -LiteralPath (Join-Path $fixture 'Work/LocalBuilds') -Filter 'source-snapshot.json' -Recurse)
    Assert-Fixture ($snapshotFiles.Count -eq 1) 'Frozen source manifest was not retained'
    $passed++; Write-Output 'PASS: concurrent main source and documentation edits preserve the installed snapshot'
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Later server source must invalidate reuse'
    Write-Fixture 'Server/src/example.cs' 'initial source'
    Assert-Fixture (Test-LocalServerBuildReusable $fixture $receipt) 'Unchanged server must reuse despite README edits'
    $sourceFile = Join-Path $fixture 'Server/src/example.cs'
    $sourceWriteTime = [IO.File]::GetLastWriteTimeUtc($sourceFile)
    Write-Fixture 'Server/src/example.cs' 'changed source'
    [IO.File]::SetLastWriteTimeUtc($sourceFile, $sourceWriteTime)
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Changed source with the original size and timestamp was reused'
    Write-Fixture 'Server/src/example.cs' 'initial source'
    Write-Fixture 'ClientTools/LauncherUI/Program.cs' 'unrelated launcher edit'
    Assert-Fixture (Test-LocalServerBuildReusable $fixture $receipt) 'Launcher-only edit invalidated server cache'
    Write-Fixture 'Directory.Build.props' '<Project />'
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Build configuration edit did not invalidate cache'
    [IO.File]::Delete((Join-Path $fixture 'Directory.Build.props'))
    $hostWriteTime = [IO.File]::GetLastWriteTimeUtc($hostFile)
    [IO.File]::WriteAllText($hostFile,'corrupt source')
    [IO.File]::SetLastWriteTimeUtc($hostFile, $hostWriteTime)
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Changed artifact with the original size and timestamp was reused'
    [IO.File]::WriteAllText($hostFile,'initial source')
    $extraArtifact=Join-Path (Split-Path -Parent $hostFile) 'unexpected.dll'
    [IO.File]::WriteAllText($extraArtifact,'unexpected')
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Changed artifact set was reused'
    [IO.File]::Delete($extraArtifact)
    Assert-Fixture (Test-LocalServerBuildReusable $fixture $receipt) 'Restored build should reuse'
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture ([pscustomobject]@{SourceDigest=$receipt.SourceDigest}))) 'Legacy incomplete receipt must rebuild'
    Write-Fixture 'Server/src/added.cs' 'new source'
    Assert-Fixture (!(Test-LocalServerBuildReusable $fixture $receipt)) 'Added source did not invalidate reuse'
    [IO.File]::Delete((Join-Path $fixture 'Server/src/added.cs'))
    Write-Fixture 'Server/src/example.cs' 'later source'
    $passed++; Write-Output 'PASS: unchanged server reuse, launcher/docs isolation, source/config and full artifact invalidation'
    $hostHash = Get-LocalCandidateFileHash $hostFile
    $receiptHash = Get-LocalCandidateFileHash $receiptFile
    foreach ($scenario in @('CandidateChange', 'CandidateAdded', 'ConfigChange', 'LocalConfigChange', 'ResourceChange')) {
        $expected = if ($scenario.StartsWith('Candidate')) { 'Source snapshot changed:' } else { 'runtime configuration or resources changed' }
        Invoke-Fixture $scenario $false $expected
        Assert-Fixture ((Get-LocalCandidateFileHash $hostFile) -ceq $hostHash) ($scenario + ': previous artifacts changed')
        Assert-Fixture ((Get-LocalCandidateFileHash $receiptFile) -ceq $receiptHash) ($scenario + ': previous receipt changed')
        Write-Fixture 'Server/config/server.json' '{}'
        Write-Fixture 'Server/config/local.json' '{}'
        Write-Fixture 'Server/Data/Pvf/Script.pvf' 'synthetic resource, not a real PVF'
        $passed++; Write-Output ('PASS: ' + $scenario + ' refuses deployment and preserves the previous installation')
    }
    $lease = [IO.File]::Open($receiptFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try { Invoke-Fixture 'ReceiptLocked' $false 'Deployment failed and the previous installation was restored' }
    finally { $lease.Dispose() }
    Assert-Fixture ((Get-LocalCandidateFileHash $hostFile) -ceq $hostHash) 'Atomic installation failure did not restore previous artifacts'
    Assert-Fixture ((Get-LocalCandidateFileHash $receiptFile) -ceq $receiptHash) 'Atomic installation failure changed the receipt'
    $passed++; Write-Output 'PASS: receipt replacement failure rolls back installed artifacts'
    $copyCandidate = Join-Path $run 'copy-source'
    [void](Invoke-LocalCandidateGit $fixture @('worktree', 'add', '--detach', $copyCandidate, 'HEAD'))
    $originalHash = ${function:Get-LocalCandidateFileHash}
    try {
        $beforeCopy = Get-LocalCandidateSourceState $fixture
        Write-Fixture 'Server/src/example.cs' 'edited between manifest and copy'
        $copied = Copy-LocalCandidateSource $beforeCopy $copyCandidate
        Assert-Fixture ($copied.SourceDigest -eq (Get-LocalCandidateSourceState $fixture).SourceDigest) 'Retry did not freeze the updated source'
        Assert-Fixture ([IO.File]::ReadAllText((Join-Path $copyCandidate 'Server/src/example.cs')) -ceq 'edited between manifest and copy') 'Retry copied stale source'
        $passed++; Write-Output 'PASS: source edited between manifest and copy automatically refreezes'

        Write-Fixture 'Server/src/stale.cs' 'untracked before rename'
        $beforeCopy = Get-LocalCandidateSourceState $fixture
        $script:copyTrigger = Join-Path $copyCandidate 'Server/src/stale.cs'
        $script:copyChanges = 0
        $script:copyFault = 'Rename'
        function Get-LocalCandidateFileHash([string]$Path) {
            $hash = & $originalHash $Path
            if ([IO.Path]::GetFullPath($Path) -eq [IO.Path]::GetFullPath($script:copyTrigger)) {
                $script:copyChanges++
                if ($script:copyFault -eq 'Rename') {
                    [IO.File]::Delete((Join-Path $fixture 'Server/src/stale.cs'))
                    Write-Fixture 'Server/src/renamed.cs' 'untracked after rename'
                    Write-Fixture 'Server/src/example.cs' 'same snapshot as renamed file'
                } elseif ($script:copyFault -eq 'Continuous') {
                    Write-Fixture 'Server/src/example.cs' ('concurrent edit ' + $script:copyChanges)
                } else { throw [UnauthorizedAccessException]::new('synthetic denied destination') }
            }
            return $hash
        }
        $copied = Copy-LocalCandidateSource $beforeCopy $copyCandidate
        Assert-Fixture ($script:copyChanges -eq 1 -and ![IO.File]::Exists((Join-Path $copyCandidate 'Server/src/stale.cs'))) 'Retry retained a removed untracked file'
        Assert-Fixture ([IO.File]::ReadAllText((Join-Path $copyCandidate 'Server/src/renamed.cs')) -ceq 'untracked after rename') 'Retry missed an added source file'
        Assert-Fixture ($copied.SourceDigest -eq (Get-LocalCandidateSourceState $fixture).SourceDigest) 'Rename retry mixed source versions'
        $passed++; Write-Output 'PASS: edits and untracked rename during copy retry the complete manifest without stale files'

        $script:copyTrigger = Join-Path $copyCandidate 'Server/src/example.cs'
        $script:copyChanges = 0; $script:copyFault = 'Continuous'
        $refused = $false
        try { Copy-LocalCandidateSource (Get-LocalCandidateSourceState $fixture) $copyCandidate | Out-Null }
        catch { $refused = $_.Exception.Message.Contains('Source kept changing during 5 snapshot attempts') }
        Assert-Fixture ($refused -and $script:copyChanges -eq 5) 'Continuous edits did not stop at the snapshot retry boundary'
        Assert-Fixture ((& $originalHash $hostFile) -ceq $hostHash -and (& $originalHash $receiptFile) -ceq $receiptHash) 'Failed copy changed the installed artifacts or receipt'
        $passed++; Write-Output 'PASS: continuous edits stop before compilation and preserve the installed version'

        $script:copyChanges = 0; $script:copyFault = 'Denied'; $refused = $false
        try { Copy-LocalCandidateSource (Get-LocalCandidateSourceState $fixture) $copyCandidate | Out-Null }
        catch { $refused = $_.Exception.Message.Contains('synthetic denied destination') }
        Assert-Fixture ($refused -and $script:copyChanges -eq 1) 'A permissions failure was retried or hidden as a source edit'
        $passed++; Write-Output 'PASS: unrelated permission failures retain their original error without retry'
    } finally {
        Set-Item Function:\Get-LocalCandidateFileHash $originalHash
        Assert-LocalCandidateNoReparse $run $copyCandidate
        [void](Invoke-LocalCandidateGit $fixture @('worktree', 'remove', '--force', $copyCandidate))
    }
    $sourceDigest = (Get-LocalCandidateSourceState $fixture).SourceDigest
    Invoke-Fixture 'GuardedSourceChange' $false 'Source snapshot changed:' $sourceDigest
    Assert-Fixture ((Get-LocalCandidateFileHash $hostFile) -ceq $hostHash -and
        (Get-LocalCandidateFileHash $receiptFile) -ceq $receiptHash) 'Source-bound build changed the installed artifacts or receipt'
    Write-Fixture 'Server/src/example.cs' 'later source'
    $passed++; Write-Output 'PASS: a guarded build refuses current source changes and preserves program rollback boundaries'

    $backup = Join-Path $fixture 'Work/mysql-backup'
    [IO.Directory]::CreateDirectory($backup) | Out-Null
    $dump = Join-Path $backup 'backup.sql'
    $manifestPath = Join-Path $backup 'manifest.json'
    $databaseId = [Guid]::NewGuid()
    $serverUuid = [Guid]::NewGuid()
    $env:S9A1_CANDIDATE_TEST_CONNECTION = 'Server=127.0.0.1;Port=33406;Database=s9a1_test_candidate;User ID=fixture;Password=synthetic-secret'
    $serverSettings = '{"Storage":{"Provider":"MySql","MySql":{"Database":"wrong_base_schema"}},"Gameplay":{"LocalAccountEnabled":true}}'
    $localSettings = ('{"Storage:MySql:Database":"s9a1_test_candidate","Storage":{"MySql":{"ServerUuid":"' + $serverUuid.ToString('D') +
        '","DatabaseId":"' + $databaseId.ToString('D') + '","ConnectionStringEnvironmentVariable":"S9A1_CANDIDATE_TEST_CONNECTION"}}}')
    Write-Fixture 'Server/config/server.json' $serverSettings
    Write-Fixture 'Server/config/local.json' $localSettings
    [IO.File]::WriteAllText($dump, '-- synthetic MySQL snapshot')
    $manifest = [ordered]@{
        Format = 'S9A1-MySqlBackup/v1'; RecoveryMode = 'FullSnapshot'; DatabaseId = $databaseId.ToString('D')
        ServerUuid = $serverUuid.ToString('D'); ServerVersion = '8.4.9'; Port = 33406; Database = 's9a1_test_candidate'
        Modules = 'foundation,local-entry'; Phase = 'Active'; WriterGeneration = 17
        StartedUtc = [DateTimeOffset]::UtcNow.AddMinutes(-1).ToString('o'); FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        Payload = 'backup.sql'; Bytes = [IO.FileInfo]::new($dump).Length; Sha256 = Get-LocalCandidateFileHash $dump
        CandidateRoot = $fixture; CandidateSourceDigest = (Get-LocalCandidateSourceState $fixture).SourceDigest
    }
    function Write-BackupManifest {
        [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json))
    }
    function Assert-BackupRefused([string]$Reason, $Proof = $null) {
        $failure = $null
        try { Assert-LocalCandidateStoppedDataBackup $fixture 'Work/mysql-backup' $Proof | Out-Null }
        catch { $failure = $_.Exception.Message }
        Assert-Fixture ($failure -and $failure.Contains($Reason) -and !$failure.Contains('synthetic-secret')) ('Wrong backup refusal: ' + $failure)
    }

    Write-BackupManifest
    $proof = Assert-LocalCandidateStoppedDataBackup $fixture 'Work/mysql-backup'
    Assert-Fixture ($proof.SourceDigest -ceq $manifest.CandidateSourceDigest -and
        $proof.ManifestSHA256 -ceq (Get-LocalCandidateFileHash $manifestPath) -and $proof.DatabaseId -eq $databaseId -and
        $proof.WriterGeneration -eq 17 -and $proof.Phase -ceq 'Active') 'Valid backup did not bind manifest, source and database generation'
    [void](Assert-LocalCandidateStoppedDataBackup $fixture $backup $proof)
    $passed++; Write-Output 'PASS: MySQL backup proof accepts exact payload, effective identity and source'

    foreach ($key in @('DatabaseId', 'ServerUuid', 'Database', 'Modules', 'Port')) {
        $value = $manifest[$key]
        $manifest[$key] = switch ($key) {
            'DatabaseId' { [Guid]::NewGuid().ToString('D') }
            'ServerUuid' { [Guid]::NewGuid().ToString('D') }
            'Database' { 's9a1_test_other' }
            'Modules' { 'foundation' }
            'Port' { 33407 }
        }
        Write-BackupManifest
        Assert-BackupRefused 'differs from the effective MySQL target'
        $manifest[$key] = $value
    }
    Write-BackupManifest
    $override = 'SERVE100_NEXT_Storage__MySql__DatabaseId'
    $oldOverride = [Environment]::GetEnvironmentVariable($override)
    try {
        [Environment]::SetEnvironmentVariable($override, [Guid]::NewGuid().ToString('D'))
        Assert-BackupRefused 'differs from the effective MySQL target'
        [Environment]::SetEnvironmentVariable($override, $databaseId.ToString('D'))
        [void](Assert-LocalCandidateStoppedDataBackup $fixture $backup)
        Write-Fixture 'Server/config/local.json' ('{"Storage:Database":"runtime/data/legacy.db",' + $localSettings.Substring(1))
        Assert-BackupRefused 'effective MySQL configuration'
        Write-Fixture 'Server/config/local.json' $localSettings
    } finally { [Environment]::SetEnvironmentVariable($override, $oldOverride) }
    $passed++; Write-Output 'PASS: manifest UUID, logical ID, schema, module and runtime-port mismatches fail closed'

    $manifest.WriterGeneration = 18
    Write-BackupManifest
    Assert-BackupRefused 'backup proof changed' $proof
    $manifest.WriterGeneration = 17
    $manifest.CandidateRoot = $run
    Write-BackupManifest
    Assert-BackupRefused 'different candidate repository'
    $manifest.CandidateRoot = $fixture
    $boundSource = $manifest.CandidateSourceDigest
    $manifest.CandidateSourceDigest = '0' * 64
    Write-BackupManifest
    Assert-BackupRefused 'backup source differs'
    $manifest.CandidateSourceDigest = $boundSource
    $manifest.Remove('WriterGeneration')
    Write-BackupManifest
    Assert-BackupRefused 'invalid MySQL backup manifest'
    $manifest.WriterGeneration = 17
    Write-BackupManifest
    $passed++; Write-Output 'PASS: backup proof rejects replaced manifests, other roots, stale source and missing generation'

    [IO.File]::WriteAllText($dump, '-- Synthetic MySQL snapshot')
    Assert-BackupRefused 'payload hash differs'
    [IO.File]::WriteAllText($dump, '-- synthetic MySQL snapshot')
    [IO.File]::WriteAllText((Join-Path $backup 'unexpected.txt'), 'extra file')
    Assert-BackupRefused 'expected backup files'
    [IO.File]::Delete((Join-Path $backup 'unexpected.txt'))
    $manifest.Payload = '../backup.sql'
    Write-BackupManifest
    Assert-BackupRefused 'invalid MySQL backup manifest'
    $manifest.Payload = 'backup.sql'
    Write-BackupManifest
    Assert-Fixture (![IO.Directory]::Exists((Join-Path $fixture 'Server/runtime/data'))) 'Candidate backup gate touched a local database directory'
    $passed++; Write-Output 'PASS: backup proof rejects tampered payloads, extra files and unsafe payload names'
    [IO.File]::WriteAllText((Join-Path $run 'result.json'), ([ordered]@{ Passed = $passed; Failed = 0; Fixture = 'Synthetic'; ClientUI = 'NOT_OBSERVED' } | ConvertTo-Json), $utf8)
    Write-Output ('Local candidate tests: ' + $passed + '/'+ $passed + '; evidence=' + $run)
} finally {
    $env:S9A1_CANDIDATE_FIXTURE_ROOT = $oldRoot
    $env:S9A1_CANDIDATE_FIXTURE_SCENARIO = $oldScenario
    $env:S9A1_CANDIDATE_TEST_CONNECTION = $oldConnection
}
