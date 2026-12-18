[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MySqlBin,
    [Parameter(Mandatory)][string]$CredentialsFile,
    [Parameter(Mandatory)][ValidateRange(1,65535)][int]$Port,
    [Parameter(Mandatory)][Guid]$ServerUuid,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_]{1,64}$')][string]$Database,
    [Parameter(Mandatory)][Guid]$DatabaseId,
    [Parameter(Mandatory)][string]$Destination,
    [string]$CandidateRoot,
    [switch]$DeterministicRehearsal,
    [switch]$PortableTriggers,
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PortableTriggers -and !$DeterministicRehearsal) { throw 'Portable triggers require the deterministic rehearsal profile.' }

. (Join-Path $PSScriptRoot 'MySql-BackupNative.ps1')
. (Join-Path $PSScriptRoot 'MySql-ReceiptGenerationGuards.ps1')
. (Join-Path $PSScriptRoot 'MySql-AssetIdentityGuards.ps1')

if ($ServerUuid -eq [Guid]::Empty -or $DatabaseId -eq [Guid]::Empty) {
    throw 'An explicit MySQL instance UUID and S9A1 logical database ID are required.'
}
$bin = (Resolve-Path -LiteralPath $MySqlBin).ProviderPath
$mysql = (Get-Item -LiteralPath (Join-Path $bin 'mysql.exe')).FullName
$mysqldump = (Get-Item -LiteralPath (Join-Path $bin 'mysqldump.exe')).FullName
$credentialItem = Get-Item -LiteralPath $CredentialsFile
if ($credentialItem.PSIsContainer -or ($credentialItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'The MySQL backup credentials must be a regular option file.'
}
$credentialPath = $credentialItem.FullName

# Only authentication comes from the option file. The target and all other
# switches come from the verified arguments below, including for mysqldump.
$section = $false
$keys = @{}
foreach ($line in [IO.File]::ReadLines($credentialPath)) {
    $entry = $line.Trim()
    if (!$entry -or $entry.StartsWith('#') -or $entry.StartsWith(';')) { continue }
    if (!$section -and $entry -ceq '[client]') { $section = $true; continue }
    if (!$section -or $entry -cnotmatch '^(user|password)\s*=\s*\S.*$' -or $keys.ContainsKey($Matches[1])) {
        throw 'Use a [client] option file containing only one user and one password.'
    }
    $keys[$Matches[1]] = $true
}
if ($keys.Count -ne 2) { throw 'The MySQL backup credentials are incomplete.' }

$target = [IO.Path]::GetFullPath($Destination).TrimEnd([IO.Path]::DirectorySeparatorChar)
$parent = Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($target))
if (!$parent.PSIsContainer -or ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Test-Path -LiteralPath $target)) {
    throw 'Select a new backup directory under an existing destination directory.'
}
$candidateSource = $null
if ($PSBoundParameters.ContainsKey('CandidateRoot')) {
    if ([string]::IsNullOrWhiteSpace($CandidateRoot)) { throw 'CandidateRoot must identify the repository being sealed.' }
    . (Join-Path $PSScriptRoot 'Build-LocalCandidate.ps1') -Root $CandidateRoot
    $candidateSource = Get-LocalCandidateSourceState $CandidateRoot
    $work = Get-LocalCandidateChildPath $candidateSource.Root 'Work'
    if (!$target.StartsWith($work + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'A candidate backup destination must be under the candidate repository Work.'
    }
    Assert-LocalCandidateNoReparse $candidateSource.Root $target
}
$stage = Join-Path $parent.FullName ('.s9a1-backup-' + [Guid]::NewGuid().ToString('N'))
$sqlPath = Join-Path $stage 'backup.sql'
$manifestPath = Join-Path $stage 'manifest.json'
$options = @("--defaults-file=$credentialPath", '--no-login-paths', '--protocol=TCP', '--host=127.0.0.1',
    "--port=$Port", '--ssl-mode=REQUIRED', '--default-character-set=utf8mb4')

$sha = [Security.Cryptography.SHA256]::Create()
try { $lockName = 's9a1:' + (Get-Hex ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Database)))).Substring(0,59) }
finally { $sha.Dispose() }
$lockProcess = $null
$dumpProcess = $null
try {
    $lockProcess = Start-MySqlProcess $mysql ($options + @('--connect-timeout=5', '--batch', '--raw', '--skip-column-names', '--unbuffered',
        '--skip-reconnect', "--database=$Database")) $true
    $null = $lockProcess.StandardError.ReadToEndAsync()
    $identitySql = 'SELECT @@version,@@version_comment,@@server_uuid,@@port,DATABASE(),HEX(database_id),phase,modules,write_admission_opened,format_version,writer_generation,writer_connection IS NULL FROM s9a1_storage_state WHERE singleton=1;'
    $identity = Read-MySqlLine $lockProcess $identitySql
    $fields = $identity -split "`t"
    $generation = 0L
    if ($fields.Count -ne 12 -or $fields[0] -notmatch '^8\.4\.\d+(?:-log)?$' -or
        !$fields[1].StartsWith('MySQL ', [StringComparison]::OrdinalIgnoreCase) -or
        $fields[2] -ne $ServerUuid.ToString('D') -or $fields[3] -ne [string]$Port -or
        $fields[4] -cne $Database -or $fields[5] -ne (Get-Hex $DatabaseId.ToByteArray()) -or
        $fields[6] -cnotin @('Validated','Active') -or $fields[7] -cnotmatch '^foundation(?:,counter(?:,adjustment)?)?(?:,local-entry(?:,cloud-auth)?)?$' -or
        $fields[8] -ne [string][int]($fields[6] -ceq 'Active') -or $fields[9] -cnotin @('1','2','3','4','5','6') -or
        ![long]::TryParse($fields[10], [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$generation) -or
        ($fields[6] -ceq 'Validated' -and ($generation -ne 0 -or $fields[11] -ne '1'))) {
        throw 'The MySQL backup target identity, version or activation state differs.'
    }
    if ((Read-MySqlLine $lockProcess "SELECT GET_LOCK('$lockName',0);") -ne '1') {
        throw 'The S9A1 MySQL maintenance lock is held by another process.'
    }
    if ((Read-MySqlLine $lockProcess $identitySql) -cne $identity) {
        throw 'The MySQL backup target changed during lock acquisition.'
    }
    $engines = Read-MySqlLine $lockProcess "SELECT COUNT(*),COALESCE(SUM(ENGINE IS NULL OR ENGINE <> 'InnoDB'),0) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA=DATABASE();"
    if ($engines -notmatch '^[1-9][0-9]*\t0$') { throw 'A consistent backup requires InnoDB base tables.' }

    Assert-MySqlAssetIdentityGuards $lockProcess $fields[7]
    Assert-MySqlReceiptGenerationGuards $lockProcess $fields[7]
    if ($DeterministicRehearsal) {
        $catalog = @"
SELECT
    (SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES AS t
     WHERE BINARY t.TABLE_SCHEMA=BINARY DATABASE() AND NOT EXISTS (
         SELECT 1 FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS AS c
         WHERE BINARY c.TABLE_SCHEMA=BINARY t.TABLE_SCHEMA AND BINARY c.TABLE_NAME=BINARY t.TABLE_NAME
           AND c.CONSTRAINT_TYPE='PRIMARY KEY'))
  + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.ROUTINES WHERE BINARY ROUTINE_SCHEMA=BINARY DATABASE())
  + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.EVENTS WHERE BINARY EVENT_SCHEMA=BINARY DATABASE())
  + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE
     WHERE BINARY TABLE_SCHEMA=BINARY DATABASE() AND REFERENCED_TABLE_SCHEMA IS NOT NULL
       AND BINARY REFERENCED_TABLE_SCHEMA<>BINARY DATABASE());
"@
        $unsupported = Read-MySqlLine $lockProcess $catalog
        if ($unsupported -ne '0') { throw 'Deterministic MySQL rehearsal requires primary keys and schema-local objects.' }
        $schemaDefaults = Read-MySqlLine $lockProcess 'SELECT DEFAULT_CHARACTER_SET_NAME,DEFAULT_COLLATION_NAME,DEFAULT_ENCRYPTION FROM INFORMATION_SCHEMA.SCHEMATA WHERE BINARY SCHEMA_NAME=BINARY DATABASE();'
        if ($schemaDefaults -cne "utf8mb4`tutf8mb4_0900_bin`tNO") {
            throw 'Deterministic MySQL rehearsal requires the published schema defaults.'
        }
    }
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $started = [DateTimeOffset]::UtcNow
    $dumpOptions = $options + @('--single-transaction', '--quick', '--set-gtid-purged=OFF', '--no-tablespaces',
        '--skip-column-statistics', '--hex-blob', '--triggers', '--skip-add-locks', '--skip-add-drop-table', '--skip-lock-tables')
    if ($DeterministicRehearsal) {
        $dumpOptions += @('--skip-comments', '--skip-dump-date', '--order-by-primary', '--skip-extended-insert')
    }
    $dumpProcess = Start-MySqlProcess $mysqldump ($dumpOptions + @("--result-file=$sqlPath", $Database)) $false
    $null = $dumpProcess.StandardError.ReadToEndAsync()
    $null = $dumpProcess.StandardOutput.ReadToEndAsync()
    if (!$dumpProcess.WaitForExit($TimeoutSeconds * 1000)) { throw 'The MySQL backup timed out.' }
    if ($dumpProcess.ExitCode -ne 0) { throw ('mysqldump failed with exit code ' + $dumpProcess.ExitCode + '.') }
    if ((Read-MySqlLine $lockProcess "SELECT IS_USED_LOCK('$lockName')=CONNECTION_ID();") -ne '1' -or
        (Read-MySqlLine $lockProcess $identitySql) -cne $identity) {
        throw 'The MySQL backup target or maintenance ownership changed during the dump.'
    }
    Assert-MySqlAssetIdentityGuards $lockProcess $fields[7]
    Assert-MySqlReceiptGenerationGuards $lockProcess $fields[7]
    if ($PortableTriggers) { Convert-MySqlPortableDump $sqlPath }
    $payload = Get-Item -LiteralPath $sqlPath
    if ($payload.Length -le 0) { throw 'The MySQL backup payload is empty.' }
    $manifest = [ordered]@{
        Format = 'S9A1-MySqlBackup/v1'
        RecoveryMode = 'FullSnapshot'
        StorageFormatVersion = [int]$fields[9]
        DatabaseId = $DatabaseId.ToString('D')
        ServerUuid = $ServerUuid.ToString('D')
        ServerVersion = $fields[0]
        Port = $Port
        Database = $Database
        Modules = $fields[7]
        Phase = $fields[6]
        WriterGeneration = $generation
        StartedUtc = $started.ToString('o')
        FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        Payload = 'backup.sql'
        Bytes = $payload.Length
        Sha256 = (Get-FileHash -LiteralPath $sqlPath -Algorithm SHA256).Hash
    }
    if ($DeterministicRehearsal) { $manifest.Add('ComparisonProfile', $(if ($PortableTriggers) { 'mysqldump-primary-key/v2' } else { 'mysqldump-primary-key/v1' })) }
    if ($candidateSource) {
        Assert-LocalCandidateSourceFrozen $candidateSource
        Assert-LocalCandidateNoReparse $candidateSource.Root $target
        $manifest.Add('CandidateRoot', $candidateSource.Root)
        $manifest.Add('CandidateSourceDigest', $candidateSource.SourceDigest)
    }
    $json = ConvertTo-Json -InputObject $manifest -Depth 4
    [IO.File]::WriteAllText($manifestPath, $json + [Environment]::NewLine, (New-Object Text.UTF8Encoding($false)))
    [IO.Directory]::Move($stage, $target)
    $json
}
finally {
    Stop-OwnedProcess $dumpProcess
    Stop-OwnedProcess $lockProcess
    foreach ($file in @($sqlPath, $manifestPath)) {
        if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    }
    if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $false) }
}
