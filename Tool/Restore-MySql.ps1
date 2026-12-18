<#
.SYNOPSIS
Verifies an S9A1 MySQL backup by restoring it into a new disposable test schema.

.DESCRIPTION
Create the reviewed backup with Backup-MySql.ps1 -DeterministicRehearsal. The
source must remain unchanged and Validated on the same restricted test fixture.
This command compares the original dump, a fresh source export and a fresh
restored export. It retains the random test schema for inspection and writes a
new redacted proof file only after verification. Independent recovery requires
a separate restore workflow and credentials confined to its target.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MySqlBin,
    [Parameter(Mandatory)][string]$ConfigPath,
    [Parameter(Mandatory)][string]$BackupDirectory,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ReviewedManifestSha256,
    [Parameter(Mandatory)][string]$ProofPath,
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'MySql-BackupNative.ps1')

function Get-MySqlRestorePath([string]$Path, [bool]$Directory) {
    $item = Get-Item -LiteralPath $Path
    if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The rehearsal requires regular files and directories.'
    }
    for ($parentPath = [IO.Path]::GetDirectoryName($item.FullName); $parentPath; $parentPath = [IO.Path]::GetDirectoryName($parentPath)) {
        if ([IO.File]::GetAttributes($parentPath) -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The rehearsal requires paths without reparse points.'
        }
    }
    return $item.FullName
}

function New-MySqlRestoreStage([string]$Parent, [string]$Name) {
    $directory = Join-Path (Get-MySqlRestorePath $Parent $true) $Name
    if (Test-Path -LiteralPath $directory) { throw 'The private MySQL restore staging path already exists.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $owner = $identity.User }
    finally { $identity.Dispose() }
    $security = [Security.AccessControl.DirectorySecurity]::new()
    $security.SetOwner($owner)
    $security.SetAccessRuleProtection($true, $false)
    $inherit = [Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [Security.AccessControl.InheritanceFlags]::ObjectInherit
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner,
        [Security.AccessControl.FileSystemRights]::FullControl, $inherit,
        [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        $created = [IO.Directory]::CreateDirectory($directory, $security)
        $actual = $created.GetAccessControl()
    } else {
        $created = [IO.FileSystemAclExtensions]::CreateDirectory($security, $directory)
        $actual = [IO.FileSystemAclExtensions]::GetAccessControl($created)
    }
    $path = Get-MySqlRestorePath $created.FullName $true
    $rules = $actual.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    if (!$actual.AreAccessRulesProtected -or $actual.GetOwner([Security.Principal.SecurityIdentifier]) -ne $owner -or
        $rules.Count -ne 1 -or $rules[0].IdentityReference -ne $owner -or $rules[0].IsInherited -or
        $rules[0].FileSystemRights -ne [Security.AccessControl.FileSystemRights]::FullControl -or
        $rules[0].AccessControlType -ne [Security.AccessControl.AccessControlType]::Allow -or
        $rules[0].InheritanceFlags -ne $inherit -or [IO.Directory]::GetFileSystemEntries($path).Length -ne 0) {
        throw 'The MySQL restore staging directory is not private and empty.'
    }
    return $path
}

function Complete-MySqlRestoreCleanup {
    [CmdletBinding()]
    param([scriptblock[]]$Actions, [bool]$HadPrimaryFailure)
    $failed = $false
    foreach ($action in $Actions) {
        try { & $action }
        catch { $failed = $true }
    }
    if ($failed) {
        if ($HadPrimaryFailure) { Write-Warning 'MySQL restore cleanup did not complete.' }
        else { throw 'MySQL restore cleanup did not complete.' }
    }
}


function Read-MySqlRestoreFixture([string]$Path) {
    $path = Get-MySqlRestorePath $Path $false
    try {
        $profile = [IO.File]::ReadAllText($path) | ConvertFrom-Json
        $options = [Data.Common.DbConnectionStringBuilder]::new()
        $options.set_ConnectionString($profile.connectionString)
        $uuid = [Guid]::Empty
        $port = 0
        if (![Guid]::TryParseExact($profile.serverUuid, 'D', [ref]$uuid) -or $uuid -eq [Guid]::Empty -or
            $profile.database -cnotmatch '\As9a1_test_[a-z0-9_]+\z' -or $options['database'] -cne $profile.database -or
            $options['server'] -cne '127.0.0.1' -or $options['sslmode'] -ine 'Required' -or
            ![int]::TryParse($options['port'], [ref]$port) -or $port -lt 1 -or $port -gt 65535 -or
            $options['user id'] -cnotmatch '\A[A-Za-z0-9_]{1,32}\z' -or [string]::IsNullOrEmpty($options['password']) -or
            @($options.Keys | Where-Object { $_ -notin @('server','port','database','user id','password','sslmode') }).Count -ne 0) {
            throw 'Unexpected test profile.'
        }
        return [pscustomobject]@{ ServerUuid = $uuid; Port = $port; Database = $profile.database
            User = $options['user id']; Password = $options['password'] }
    } catch { throw 'Use the exact restricted loopback MySQL test fixture profile.' }
}

function ConvertTo-MySqlRestoreOption([string]$Value) {
    if ($Value -match '[\x00\r\n]') { throw 'The test fixture option file cannot encode an authentication field.' }
    return '"' + $Value.Replace('\', '\\').Replace('"', '\"') + '"'
}

function Invoke-MySqlRestoreQuery([string]$Database, [string]$Sql) {
    $process = Start-MySqlProcess $mysql ($clientOptions + @("--database=$Database", '--execute', $Sql)) $false
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit([Math]::Min($TimeoutSeconds, 30) * 1000)) { throw 'The MySQL fixture query timed out.' }
        if ($process.ExitCode -ne 0) { throw ('The MySQL fixture query failed (exit=' + $process.ExitCode + ').') }
        return $output.GetAwaiter().GetResult().TrimEnd("`r", "`n")
    } finally { Stop-OwnedProcess $process }
}

function Assert-MySqlRestoreFixture($Fixture) {
    $facts = (Invoke-MySqlRestoreQuery $Fixture.Database 'SELECT @@version,@@version_comment,@@server_uuid,@@port,DATABASE(),CURRENT_USER(),CURRENT_ROLE();') -split "`t"
    if ($facts.Count -ne 7 -or $facts[0] -notmatch '\A8\.4\.\d+(?:-log)?\z' -or
        !$facts[1].StartsWith('MySQL ', [StringComparison]::OrdinalIgnoreCase) -or
        $facts[2] -ine $Fixture.ServerUuid.ToString('D') -or $facts[3] -ne [string]$Fixture.Port -or
        $facts[4] -cne $Fixture.Database -or !$facts[5].StartsWith($Fixture.User + '@', [StringComparison]::Ordinal)) {
        throw 'The MySQL restore fixture endpoint or authenticated account differs.'
    }

    if ($facts[6] -cne 'NONE') { throw 'The MySQL restore fixture must have no active roles.' }

    # The FOR CURRENT_USER form omits server-wide mandatory role grants.
    $scoped = $false
    foreach ($grant in ((Invoke-MySqlRestoreQuery $Fixture.Database 'SHOW GRANTS;') -split '\r?\n')) {
        $recipient = $grant.IndexOf(' TO ', [StringComparison]::Ordinal)
        if ($recipient -lt 0 -or $grant.Contains('WITH GRANT OPTION')) { throw 'The MySQL restore fixture has an unexpected grant.' }
        $permission = $grant.Substring(0, $recipient)
        if ($permission -ceq 'GRANT USAGE ON *.*') { continue }
        if (!$permission.StartsWith('GRANT ', [StringComparison]::Ordinal) -or
            !$permission.EndsWith(' ON `s9a1\_test\_%`.*', [StringComparison]::Ordinal)) {
            throw 'The MySQL restore fixture grants must be restricted to the s9a1_test_ prefix.'
        }
        $scoped = $true
    }
    if (!$scoped) { throw 'The MySQL restore fixture lacks the dedicated test schema grant.' }
    return $facts[0]
}

function Import-MySqlRestorePayload([IO.FileStream]$Payload, [string]$Database) {
    # Noninteractive binary mode permits the dump's DELIMITER commands.
    $process = Start-MySqlProcess $mysql ($clientOptions + @("--database=$Database",
        '--binary-mode', '--skip-system-command', '--local-infile=0')) $true
    try {
        $null = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $restoreInput = $process.StandardInput.BaseStream
        try {
            $copy = $Payload.CopyToAsync($restoreInput)
            if (!$copy.Wait($TimeoutSeconds * 1000)) { throw 'The MySQL restore transfer timed out.' }
        } catch [AggregateException] { throw 'The MySQL restore client stopped consuming the reviewed SQL payload.' }
        $restoreInput.Dispose()
        $remaining = [Math]::Max(0, $TimeoutSeconds * 1000 - $timer.ElapsedMilliseconds)
        if (!$process.WaitForExit([int]$remaining)) { throw 'The MySQL restore timed out.' }
        if ($process.ExitCode -ne 0) { throw ('The MySQL restore failed (exit=' + $process.ExitCode + ').') }
    } finally { Stop-OwnedProcess $process }
}

function Read-MySqlRestoreBackup([IO.FileStream]$Manifest, [IO.FileStream]$Payload, $Fixture) {
    if ($Manifest.Length -le 0 -or $Manifest.Length -gt 65536) { throw 'Invalid reviewed MySQL backup manifest size.' }
    $manifestSha = (Get-FileHash -InputStream $Manifest -Algorithm SHA256).Hash
    if ($manifestSha -ine $ReviewedManifestSha256) { throw 'The MySQL backup manifest differs from the reviewed digest.' }
    $Manifest.Position = 0
    $reader = [IO.StreamReader]::new($Manifest, [Text.UTF8Encoding]::new($false, $true), $false, 4096, $true)
    try {
        $raw = $reader.ReadToEnd()
        if ($raw -notmatch '\A\s*\{') { throw 'Expected a JSON object.' }
        $backup = $raw | ConvertFrom-Json
    } catch { throw 'The reviewed MySQL backup manifest is malformed.' }
    finally { $reader.Dispose() }

    $databaseId = [Guid]::Empty
    $uuid = [Guid]::Empty
    if ($backup.Format -cne 'S9A1-MySqlBackup/v1' -or $backup.RecoveryMode -cne 'FullSnapshot' -or
        $backup.ComparisonProfile -cne 'mysqldump-primary-key/v1' -or $backup.Phase -cne 'Validated' -or
        ($backup.WriterGeneration -isnot [int] -and $backup.WriterGeneration -isnot [long]) -or $backup.WriterGeneration -ne 0 -or
        $backup.Database -cnotmatch '\As9a1_test_[a-f0-9]{32}\z' -or $backup.Database -ceq $Fixture.Database -or
        $backup.Modules -cnotmatch '\Afoundation(?:,counter(?:,adjustment)?)?(?:,local-entry(?:,cloud-auth)?)?\z' -or
        ![Guid]::TryParseExact($backup.DatabaseId, 'D', [ref]$databaseId) -or $databaseId -eq [Guid]::Empty -or
        ![Guid]::TryParseExact($backup.ServerUuid, 'D', [ref]$uuid) -or $uuid -ne $Fixture.ServerUuid -or
        ($backup.Port -isnot [int] -and $backup.Port -isnot [long]) -or $backup.Port -ne $Fixture.Port -or
        $backup.Payload -cne 'backup.sql' -or ($backup.Bytes -isnot [int] -and $backup.Bytes -isnot [long]) -or
        $backup.Bytes -le 0 -or $backup.Sha256 -notmatch '\A[0-9a-fA-F]{64}\z') {
        throw 'The reviewed backup does not identify a validated deterministic snapshot on this isolated MySQL fixture.'
    }
    if ($Payload.Length -ne $backup.Bytes -or (Get-FileHash -InputStream $Payload -Algorithm SHA256).Hash -ine $backup.Sha256) {
        throw 'The MySQL backup payload differs from its reviewed manifest.'
    }
    $Payload.Position = 0
    return $backup
}

function Remove-MySqlRestoreComparison([string]$Directory) {
    if (![IO.Directory]::Exists($Directory)) { return }
    $null = Get-MySqlRestorePath $Directory $true
    foreach ($name in @('backup.sql','manifest.json')) { [IO.File]::Delete((Join-Path $Directory $name)) }
    [IO.Directory]::Delete($Directory, $false)
}

$bin = Get-MySqlRestorePath $MySqlBin $true
$mysql = Get-MySqlRestorePath (Join-Path $bin 'mysql.exe') $false
$backupRoot = Get-MySqlRestorePath $BackupDirectory $true
$manifestPath = Get-MySqlRestorePath (Join-Path $backupRoot 'manifest.json') $false
$payloadPath = Get-MySqlRestorePath (Join-Path $backupRoot 'backup.sql') $false
$proof = [IO.Path]::GetFullPath($ProofPath)
$parent = Get-MySqlRestorePath ([IO.Path]::GetDirectoryName($proof)) $true
if (Test-Path -LiteralPath $proof) { throw 'Select a new restore proof path.' }
$fixture = Read-MySqlRestoreFixture $ConfigPath
$runName = '.s9a1-restore-' + [Guid]::NewGuid().ToString('N')
$pendingProof = Join-Path $parent ($runName + '.tmp')
$ownsPendingProof = $false
$stage = $null
$manifestStream = $null
$payloadStream = $null
$target = $null
$primaryFailure = $null
try {
    $manifestStream = [IO.File]::OpenRead($manifestPath)
    $payloadStream = [IO.File]::OpenRead($payloadPath)
    $backup = Read-MySqlRestoreBackup $manifestStream $payloadStream $fixture
    $userTemp = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Temp'
    $stage = New-MySqlRestoreStage $userTemp $runName
    $credentials = Join-Path $stage 'client.local.cnf'
    $sourceCompare = Join-Path $stage 'source'
    $targetCompare = Join-Path $stage 'restored'
    try {
        [IO.File]::WriteAllLines($credentials, [string[]]@('[client]', ('user=' + (ConvertTo-MySqlRestoreOption $fixture.User)),
            ('password=' + (ConvertTo-MySqlRestoreOption $fixture.Password))), [Text.UTF8Encoding]::new($false))
    } catch { throw 'The temporary MySQL fixture option file could not be written.' }
    $clientOptions = @("--defaults-file=$credentials", '--no-login-paths', '--protocol=TCP', '--host=127.0.0.1',
        "--port=$($fixture.Port)", '--ssl-mode=REQUIRED', '--connect-timeout=5', '--skip-reconnect',
        '--default-character-set=utf8mb4', '--batch', '--raw', '--skip-column-names')
    if ((Assert-MySqlRestoreFixture $fixture) -cne $backup.ServerVersion) {
        throw 'The live MySQL fixture version differs from the reviewed snapshot.'
    }

    $backupTool = Join-Path $PSScriptRoot 'Backup-MySql.ps1'
    $backupArgs = @{ MySqlBin=$bin; CredentialsFile=$credentials; Port=$fixture.Port; ServerUuid=$fixture.ServerUuid
        DatabaseId=[Guid]$backup.DatabaseId; TimeoutSeconds=$TimeoutSeconds; DeterministicRehearsal=$true }
    # The original source is read-only. Requiring a reproducible dump before
    # executing the reviewed SQL also confines this rehearsal to trusted dump syntax.
    $source = (& $backupTool @backupArgs -Database $backup.Database -Destination $sourceCompare) | ConvertFrom-Json
    if ($source.Sha256 -ine $backup.Sha256 -or $source.Bytes -ne $backup.Bytes -or $source.Modules -cne $backup.Modules -or
        $source.Phase -cne $backup.Phase -or $source.WriterGeneration -ne $backup.WriterGeneration) {
        throw 'The reviewed backup does not reproduce from the unchanged source fixture.'
    }

    $target = 's9a1_test_' + [Guid]::NewGuid().ToString('N')
    if ($target -ceq $backup.Database -or $target -ceq $fixture.Database) { throw 'A distinct random restore schema is required.' }
    $null = Invoke-MySqlRestoreQuery $fixture.Database "CREATE DATABASE $target CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin;"
    if ((Invoke-MySqlRestoreQuery $target 'SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE BINARY TABLE_SCHEMA=BINARY DATABASE();') -ne '0') {
        throw 'The newly created MySQL restore schema is not empty.'
    }
    Import-MySqlRestorePayload $payloadStream $target

    $restored = (& $backupTool @backupArgs -Database $target -Destination $targetCompare) | ConvertFrom-Json
    if ($restored.Sha256 -ine $backup.Sha256 -or $restored.Bytes -ne $backup.Bytes -or
        $restored.Modules -cne $backup.Modules -or $restored.Phase -cne $backup.Phase -or
        $restored.WriterGeneration -ne $backup.WriterGeneration) {
        throw 'The restored MySQL schema and data differ from the verified source snapshot.'
    }
    $receipt = [ordered]@{
        Format = 'S9A1-MySqlRestoreProof/v1'
        Outcome = 'Verified'
        Verification = 'SourceAndRestoredCanonicalDump'
        ComparisonProfile = $backup.ComparisonProfile
        RecoveryMode = $backup.RecoveryMode
        ServerUuid = $fixture.ServerUuid.ToString('D')
        Port = $fixture.Port
        Database = $backup.Database
        DatabaseId = ([Guid]$backup.DatabaseId).ToString('D')
        Modules = $backup.Modules
        Phase = $backup.Phase
        WriterGeneration = $backup.WriterGeneration
        ManifestSha256 = $ReviewedManifestSha256.ToUpperInvariant()
        BackupSha256 = $source.Sha256
        Bytes = $backup.Bytes
        RestoredDatabase = $target
        RestoredSha256 = $restored.Sha256
        VerifiedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    }
    $json = ConvertTo-Json -InputObject $receipt -Depth 4
    $pending = [IO.File]::Open($pendingProof, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $ownsPendingProof = $true
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine)
        $pending.Write($bytes, 0, $bytes.Length)
        $pending.Flush($true)
    } finally { $pending.Dispose() }
    [IO.File]::Move($pendingProof, $proof)
    $ownsPendingProof = $false
}
catch {
    $primaryFailure = $_
    if ($target) { Write-Warning ('Inspect the retained disposable restore target ' + $target + '.') }
    throw
}
finally {
    Complete-MySqlRestoreCleanup @(
        { if ($stage) { $null = Get-MySqlRestorePath $stage $true; [IO.File]::Delete($credentials) } },
        { if ($manifestStream) { $manifestStream.Dispose() } },
        { if ($payloadStream) { $payloadStream.Dispose() } },
        { if ($ownsPendingProof) { [IO.File]::Delete($pendingProof) } },
        { if ($stage) { Remove-MySqlRestoreComparison $sourceCompare } },
        { if ($stage) { Remove-MySqlRestoreComparison $targetCompare } },
        { if ($stage) { $null = Get-MySqlRestorePath $stage $true; [IO.Directory]::Delete($stage, $false) } }
    ) ($null -ne $primaryFailure)
}
$json