<#
.SYNOPSIS
Restores a reviewed deterministic MySQL backup into one precreated disposable schema.

.DESCRIPTION
Use an owner-only option file containing [client], user and password. The account
needs direct SELECT, INSERT, UPDATE, CREATE, REFERENCES, ALTER and TRIGGER grants on the
exact disposable target schema. The source server is never contacted. The tool
preserves the backed-up phase and writer generation and retains the target for
inspection. Keep the target isolated from other writers throughout rehearsal.
Runtime access and any recovery cutover are separate operations.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MySqlBin,
    [Parameter(Mandatory)][string]$CredentialsFile,
    [Parameter(Mandatory)][Guid]$TargetServerUuid,
    [Parameter(Mandatory)][ValidateRange(1,65535)][int]$TargetPort,
    [Parameter(Mandatory)][ValidatePattern('\As9a1_test_[a-f0-9]{32}\z')][string]$TargetDatabase,
    [Parameter(Mandatory)][string]$BackupDirectory,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ReviewedManifestSha256,
    [Parameter(Mandatory)][string]$ProofPath,
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
. (Join-Path $PSScriptRoot 'MySql-BackupNative.ps1')
. (Join-Path $PSScriptRoot 'MySql-ReceiptGenerationGuards.ps1')
. (Join-Path $PSScriptRoot 'MySql-AssetIdentityGuards.ps1')

function Get-MySqlStandalonePath([string]$Path, [bool]$Directory) {
    $item = Get-Item -LiteralPath $Path
    if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Standalone restore requires regular files and directories.'
    }
    for ($parent = [IO.Path]::GetDirectoryName($item.FullName); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
        if ([IO.File]::GetAttributes($parent) -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Standalone restore requires paths without reparse points.'
        }
    }
    return $item
}

function Read-MySqlStandaloneUser([IO.FileInfo]$File, [IO.FileStream]$Stream) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $owner = $identity.User }
    finally { $identity.Dispose() }
    $acl = if ($PSVersionTable.PSEdition -eq 'Desktop') { $File.GetAccessControl() }
        else { [IO.FileSystemAclExtensions]::GetAccessControl($File) }
    $otherAccess = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference -ne $owner })
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $owner -or $otherAccess.Count -ne 0) {
        throw 'The standalone restore option file must be owner-only.'
    }
    if ($Stream.Length -le 0 -or $Stream.Length -gt 8192) { throw 'Invalid standalone restore option file size.' }
    $reader = [IO.StreamReader]::new($Stream, [Text.UTF8Encoding]::new($false, $true), $false, 1024, $true)
    $section = $false
    $user = $null
    $hasPassword = $false
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            $entry = $line.Trim()
            if (!$entry -or $entry.StartsWith('#') -or $entry.StartsWith(';')) { continue }
            if (!$section -and $entry -ceq '[client]') { $section = $true; continue }
            if ($section -and !$user -and $entry -cmatch '\Auser\s*=\s*(?:"([A-Za-z0-9_]{1,32})"|([A-Za-z0-9_]{1,32}))\z') {
                $user = if ($Matches[1]) { $Matches[1] } else { $Matches[2] }
                continue
            }
            if ($section -and !$hasPassword -and $entry -cmatch '\Apassword\s*=\s*\S[^\x00]*\z') {
                $hasPassword = $true
                continue
            }
            throw 'Use an option file containing only one user and password.'
        }
    } catch { throw 'Use an option file containing only one user and password.' }
    finally { $reader.Dispose() }
    if (!$user -or !$hasPassword) { throw 'The standalone restore option file is incomplete.' }
    return $user
}

function Assert-MySqlStandaloneGrants([string[]]$Grants, [string]$Database, [string]$Account, [bool]$PartialRevokes) {
    $parts = $Account.Split('@')
    $recipient = ' TO `' + $parts[0] + '`@`' + $parts[1] + '`'
    $globalUsage = 'GRANT USAGE ON *.*' + $recipient
    $scoped = @($Grants | Where-Object { $_ -cne $globalUsage })
    if ($Grants.Count -ne 2 -or $scoped.Count -ne 1 -or !$scoped[0].StartsWith('GRANT ', [StringComparison]::Ordinal) -or
        !$scoped[0].EndsWith($recipient, [StringComparison]::Ordinal)) {
        throw 'Standalone restore requires only direct grants on the exact target schema.'
    }
    $body = $scoped[0].Substring(6, $scoped[0].Length - 6 - $recipient.Length)
    $separator = $body.IndexOf(' ON ', [StringComparison]::Ordinal)
    if ($separator -lt 0) { throw 'Standalone restore requires only direct grants on the exact target schema.' }
    $scope = $body.Substring($separator + 4)
    $escaped = '`' + $Database.Replace('_', '\_') + '`.*'
    $literal = '`' + $Database + '`.*'
    $permissions = ($body.Substring(0, $separator) -csplit ', ' | Sort-Object -CaseSensitive) -join ','
    if (($scope -cne $escaped -and (!$PartialRevokes -or $scope -cne $literal)) -or
        $permissions -cne 'ALTER,CREATE,INSERT,REFERENCES,SELECT,TRIGGER,UPDATE') {
        throw 'Standalone restore requires only the seven restore privileges on the literal target schema.'
    }
}

function Read-MySqlStandaloneGrants([Diagnostics.Process]$Process) {
    $end = 'S9A1_STANDALONE_GRANTS_END'
    $line = Read-MySqlLine $Process "SHOW GRANTS; SELECT '$end';"
    for ($index = 0; $index -lt 8; $index++) {
        if ($line -ceq $end) { return }
        $line
        $next = $Process.StandardOutput.ReadLineAsync()
        if (!$next.Wait(12000) -or $null -eq $next.Result) { throw 'The target grant query did not complete.' }
        $line = $next.Result
    }
    throw 'The target has unexpected grant entries.'
}

function Read-MySqlStandaloneManifest([IO.FileStream]$Manifest, [IO.FileStream]$Payload) {
    if ($Manifest.Length -le 0 -or $Manifest.Length -gt 65536) { throw 'Invalid standalone restore manifest size.' }
    if ((Get-FileHash -InputStream $Manifest -Algorithm SHA256).Hash -ine $ReviewedManifestSha256) {
        throw 'The backup manifest differs from the independently reviewed digest.'
    }
    $Manifest.Position = 0
    $reader = [IO.StreamReader]::new($Manifest, [Text.UTF8Encoding]::new($false, $true), $false, 4096, $true)
    try {
        $raw = $reader.ReadToEnd()
        if ($raw -notmatch '\A\s*\{') { throw 'Expected a JSON object.' }
        $backup = $raw | ConvertFrom-Json
        foreach ($name in @('Format','RecoveryMode','ComparisonProfile','Database','ServerUuid','ServerVersion','DatabaseId','Phase',
                'Modules','Payload','Sha256')) {
            if ($backup.$name -isnot [string]) { throw 'Expected a string manifest field.' }
        }
        $sourceUuid = [Guid]::Empty
        $databaseId = [Guid]::Empty
        if ($backup.Format -cne 'S9A1-MySqlBackup/v1' -or $backup.RecoveryMode -cne 'FullSnapshot' -or
            $backup.ComparisonProfile -cnotin @('mysqldump-primary-key/v1','mysqldump-primary-key/v2') -or $backup.Phase -cnotin @('Validated','Active') -or
            ($backup.WriterGeneration -isnot [int] -and $backup.WriterGeneration -isnot [long]) -or $backup.WriterGeneration -lt 0 -or
            ($backup.Phase -ceq 'Validated' -and $backup.WriterGeneration -ne 0) -or
            $backup.Database -cnotmatch '\A[A-Za-z0-9_]{1,64}\z' -or $backup.ServerVersion -notmatch '\A8\.4\.\d+(?:-log)?\z' -or
            $backup.Modules -cnotmatch '\Afoundation(?:,counter(?:,adjustment)?)?(?:,local-entry(?:,cloud-auth)?)?\z' -or
            ![Guid]::TryParseExact($backup.DatabaseId, 'D', [ref]$databaseId) -or $databaseId -eq [Guid]::Empty -or
            ![Guid]::TryParseExact($backup.ServerUuid, 'D', [ref]$sourceUuid) -or $sourceUuid -eq [Guid]::Empty -or
            ($backup.Port -isnot [int] -and $backup.Port -isnot [long]) -or $backup.Port -lt 1 -or $backup.Port -gt 65535 -or
            $backup.Payload -cne 'backup.sql' -or ($backup.Bytes -isnot [int] -and $backup.Bytes -isnot [long]) -or
            $backup.Bytes -le 0 -or $backup.Sha256 -notmatch '\A[0-9a-fA-F]{64}\z') {
            throw 'Unsupported deterministic snapshot.'
        }
    } catch { throw 'The reviewed manifest does not identify a supported deterministic full snapshot.' }
    finally { $reader.Dispose() }
    # Old v1 manifests predate the storage-format field and describe format 1.
    $storageFormat = 1
    if ($backup.PSObject.Properties['StorageFormatVersion']) {
        if (($backup.StorageFormatVersion -isnot [int] -and $backup.StorageFormatVersion -isnot [long]) -or
            $backup.StorageFormatVersion -lt 1 -or $backup.StorageFormatVersion -gt 6) {
            throw 'The reviewed snapshot storage format is unsupported.'
        }
        $storageFormat = [int]$backup.StorageFormatVersion
    }
    $backup | Add-Member -NotePropertyName ReviewedStorageFormatVersion -NotePropertyValue $storageFormat
    if ($sourceUuid -eq $TargetServerUuid -and $backup.Database -ieq $TargetDatabase) {
        throw 'The standalone restore target must differ from the original database.'
    }
    if ($Payload.Length -ne $backup.Bytes -or (Get-FileHash -InputStream $Payload -Algorithm SHA256).Hash -ine $backup.Sha256) {
        throw 'The backup payload differs from the reviewed manifest.'
    }
    $Payload.Position = 0
    return $backup
}

function Wait-MySqlStandaloneTransfer([Threading.Tasks.Task]$Transfer, [string]$Operation) {
    try {
        if (!$Transfer.Wait($TimeoutSeconds * 1000)) { throw ('The MySQL ' + $Operation + ' transfer timed out.') }
    } catch [AggregateException] { throw ('The MySQL ' + $Operation + ' transfer failed.') }
}

function Wait-MySqlStandaloneExit([Diagnostics.Process]$Process, [Diagnostics.Stopwatch]$Timer, [string]$Operation) {
    $remaining = [int][Math]::Max(0, $TimeoutSeconds * 1000 - $Timer.ElapsedMilliseconds)
    if (!$Process.WaitForExit($remaining)) { throw ('The MySQL ' + $Operation + ' timed out.') }
    if ($Process.ExitCode -ne 0) { throw ('The MySQL ' + $Operation + ' failed (exit=' + $Process.ExitCode + ').') }
}

function Import-MySqlStandalonePayload([IO.FileStream]$Payload) {
    $process = Start-MySqlProcess $mysql ($clientOptions + @("--database=$TargetDatabase", '--connect-timeout=5',
        '--skip-reconnect', '--batch', '--binary-mode', '--skip-system-command', '--local-infile=0',
        '--init-command=SET ROLE NONE')) $true
    try {
        $null = $process.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
        $null = $process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $restoreInput = $process.StandardInput.BaseStream
        Wait-MySqlStandaloneTransfer ($Payload.CopyToAsync($restoreInput)) 'standalone import'
        $restoreInput.Dispose()
        Wait-MySqlStandaloneExit $process $timer 'standalone import'
    } finally { Stop-OwnedProcess $process }
}

function New-MySqlStandaloneExportFile([string]$Path) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $owner = $identity.User }
    finally { $identity.Dispose() }
    $security = [Security.AccessControl.FileSecurity]::new()
    $security.SetOwner($owner)
    $security.SetAccessRuleProtection($true, $false)
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner,
        [Security.AccessControl.FileSystemRights]::FullControl, [Security.AccessControl.AccessControlType]::Allow))
    $rights = [Security.AccessControl.FileSystemRights]::Write
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        return [IO.FileStream]::new($Path, [IO.FileMode]::CreateNew, $rights, [IO.FileShare]::None, 4096, [IO.FileOptions]::None, $security)
    }
    return [IO.FileSystemAclExtensions]::Create([IO.FileInfo]::new($Path), [IO.FileMode]::CreateNew, $rights,
        [IO.FileShare]::None, 4096, [IO.FileOptions]::None, $security)
}

function Get-MySqlStandaloneRedump {
    # --result-file preserves the producer's line endings on Windows.
    $temp = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'Temp'
    $file = Join-Path (Get-MySqlStandalonePath $temp $true).FullName ('.s9a1-standalone-export-' + [Guid]::NewGuid().ToString('N') + '.sql')
    $process = $null
    $owned = $false
    $failure = $null
    try {
        $stage = New-MySqlStandaloneExportFile $file
        $owned = $true
        $stage.Dispose()
        # Reproduce the exact reviewed producer profile, including portable
        # trigger ownership normalization for v2.
        $process = Start-MySqlProcess $mysqldump ($clientOptions + @('--single-transaction', '--quick',
            '--set-gtid-purged=OFF', '--no-tablespaces', '--skip-column-statistics', '--hex-blob', '--triggers',
            '--skip-add-locks', '--skip-add-drop-table', '--skip-lock-tables', '--skip-comments', '--skip-dump-date',
            '--order-by-primary', '--skip-extended-insert', "--result-file=$file", $TargetDatabase)) $false
        $null = $process.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
        $null = $process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        Wait-MySqlStandaloneExit $process ([Diagnostics.Stopwatch]::StartNew()) 'canonical export'
        if ($backup.ComparisonProfile -ceq 'mysqldump-primary-key/v2') { Convert-MySqlPortableDump $file }
        return (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    } catch {
        $failure = $_
        throw
    } finally {
        try {
            try { Stop-OwnedProcess $process }
            finally { if ($owned) { [IO.File]::Delete($file) } }
        } catch {
            if ($failure) { Write-Warning 'Standalone restore comparison cleanup did not complete.' }
            else { throw 'Standalone restore comparison cleanup did not complete.' }
        }
    }
}


function Read-MySqlStandaloneState([Diagnostics.Process]$Process, $Backup) {
    $query = 'SELECT HEX(database_id),modules,phase,writer_generation,write_admission_opened,writer_connection IS NULL,format_version FROM s9a1_storage_state WHERE singleton=1 AND (SELECT COUNT(*) FROM s9a1_storage_state)=1;'
    $state = Read-MySqlLine $Process $query
    $fields = $state -split "`t"
    if ($fields.Count -ne 7 -or $fields[0] -ine (Get-Hex (([Guid]$Backup.DatabaseId).ToByteArray())) -or
        $fields[1] -cne $Backup.Modules -or $fields[2] -cne $Backup.Phase -or
        $fields[3] -cne [string]$Backup.WriterGeneration -or $fields[4] -ne [string][int]($Backup.Phase -ceq 'Active') -or
        ($Backup.Phase -ceq 'Validated' -and $fields[5] -ne '1') -or $fields[6] -ne [string]$Backup.ReviewedStorageFormatVersion) {
        throw 'The restored logical identity or lifecycle state differs from the reviewed snapshot.'
    }
    return $state
}

function Assert-MySqlStandaloneTriggers([Diagnostics.Process]$Process, [string]$Modules) {
    Assert-MySqlReceiptGenerationGuards $Process $Modules
    $definers = 'SELECT COUNT(*) FROM INFORMATION_SCHEMA.TRIGGERS WHERE BINARY TRIGGER_SCHEMA=BINARY DATABASE() AND BINARY DEFINER<>BINARY CURRENT_USER();'
    if ((Read-MySqlLine $Process $definers) -ne '0') {
        throw 'The restored triggers must use the scoped restore account as definer.'
    }
    Assert-MySqlAssetIdentityGuards $Process $Modules
}

if ($TargetServerUuid -eq [Guid]::Empty) { throw 'An explicit target MySQL instance UUID is required.' }
$bin = (Get-MySqlStandalonePath $MySqlBin $true).FullName
$mysql = (Get-MySqlStandalonePath (Join-Path $bin 'mysql.exe') $false).FullName
$mysqldump = (Get-MySqlStandalonePath (Join-Path $bin 'mysqldump.exe') $false).FullName
$directory = (Get-MySqlStandalonePath $BackupDirectory $true).FullName
$manifestPath = (Get-MySqlStandalonePath (Join-Path $directory 'manifest.json') $false).FullName
$payloadPath = (Get-MySqlStandalonePath (Join-Path $directory 'backup.sql') $false).FullName
$credential = Get-MySqlStandalonePath $CredentialsFile $false
$proof = [IO.Path]::GetFullPath($ProofPath)
$parent = (Get-MySqlStandalonePath ([IO.Path]::GetDirectoryName($proof)) $true).FullName
if (Test-Path -LiteralPath $proof) { throw 'Select a new standalone restore proof path.' }
$pendingProof = Join-Path $parent ('.s9a1-standalone-' + [Guid]::NewGuid().ToString('N') + '.tmp')
$ownsPending = $false
$manifestStream = $null
$payloadStream = $null
$credentialStream = $null
$lockProcess = $null
$primaryFailure = $null
$importStarted = $false
try {
    $manifestStream = [IO.File]::OpenRead($manifestPath)
    $payloadStream = [IO.File]::OpenRead($payloadPath)
    $backup = Read-MySqlStandaloneManifest $manifestStream $payloadStream
    $credentialStream = [IO.File]::OpenRead($credential.FullName)
    $user = Read-MySqlStandaloneUser $credential $credentialStream
    $clientOptions = @("--defaults-file=$($credential.FullName)", '--no-login-paths', '--protocol=TCP', '--host=127.0.0.1',
        "--port=$TargetPort", '--ssl-mode=REQUIRED', '--default-character-set=utf8mb4')
    $lockProcess = Start-MySqlProcess $mysql ($clientOptions + @('--connect-timeout=5', '--skip-reconnect',
        '--batch', '--raw', '--skip-column-names', '--unbuffered', "--database=$TargetDatabase")) $true
    $null = $lockProcess.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
    $identitySql = 'SELECT @@version,@@version_comment,@@server_uuid,@@port,DATABASE(),CURRENT_USER(),CURRENT_ROLE(),@@partial_revokes;'
    $identity = Read-MySqlLine $lockProcess $identitySql
    $fields = $identity -split "`t"
    if ($fields.Count -ne 8 -or $fields[0] -cne $backup.ServerVersion -or
        !$fields[1].StartsWith('MySQL ', [StringComparison]::OrdinalIgnoreCase) -or $fields[2] -ine $TargetServerUuid.ToString('D') -or
        $fields[3] -ne [string]$TargetPort -or $fields[4] -cne $TargetDatabase -or
        $fields[5] -cnotin @(($user+'@localhost'), ($user+'@127.0.0.1')) -or $fields[6] -cne 'NONE' -or $fields[7] -notin @('0','1')) {
        throw 'The standalone restore target endpoint or role-free authenticated account differs.'
    }
    $grants = @(Read-MySqlStandaloneGrants $lockProcess)
    Assert-MySqlStandaloneGrants $grants $TargetDatabase $fields[5] ($fields[7] -eq '1')
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $lockName = 's9a1:' + (Get-Hex ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($TargetDatabase)))).Substring(0,59) }
    finally { $sha.Dispose() }
    if ((Read-MySqlLine $lockProcess "SELECT GET_LOCK('$lockName',0);") -ne '1' -or
        (Read-MySqlLine $lockProcess $identitySql) -cne $identity) {
        throw 'The exact standalone restore target could not be locked.'
    }
    $ownerSql = "SELECT IS_USED_LOCK('$lockName')=CONNECTION_ID();"
    $defaults = 'SELECT DEFAULT_CHARACTER_SET_NAME,DEFAULT_COLLATION_NAME,DEFAULT_ENCRYPTION FROM INFORMATION_SCHEMA.SCHEMATA WHERE BINARY SCHEMA_NAME=BINARY DATABASE();'
    if ((Read-MySqlLine $lockProcess $defaults) -cne "utf8mb4`tutf8mb4_0900_bin`tNO") {
        throw 'The precreated restore schema differs from the published schema defaults.'
    }
    $objects = @"
SELECT (SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE BINARY TABLE_SCHEMA=BINARY DATABASE())
     + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.TRIGGERS WHERE BINARY TRIGGER_SCHEMA=BINARY DATABASE())
     + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.ROUTINES WHERE BINARY ROUTINE_SCHEMA=BINARY DATABASE())
     + (SELECT COUNT(*) FROM INFORMATION_SCHEMA.EVENTS WHERE BINARY EVENT_SCHEMA=BINARY DATABASE());
"@
    if ((Read-MySqlLine $lockProcess $objects) -ne '0') {
        throw 'Standalone restore requires a precreated empty target schema.'
    }
    $importStarted = $true
    Import-MySqlStandalonePayload $payloadStream
    $state = Read-MySqlStandaloneState $lockProcess $backup
    Assert-MySqlStandaloneTriggers $lockProcess $backup.Modules
    $restoredSha = Get-MySqlStandaloneRedump
    if ($restoredSha -ine $backup.Sha256 -or (Read-MySqlLine $lockProcess $identitySql) -cne $identity -or
        (Read-MySqlLine $lockProcess $ownerSql) -ne '1' -or (Read-MySqlStandaloneState $lockProcess $backup) -cne $state) {
        throw 'The canonical restore export, target identity or maintenance ownership differs.'
    }
    $receipt = [ordered]@{
        Format = 'S9A1-MySqlStandaloneRestoreProof/v1'
        Outcome = 'Verified'
        Verification = 'ReviewedSnapshotAndCanonicalRedump'
        RecoveryMode = $backup.RecoveryMode
        ComparisonProfile = $backup.ComparisonProfile
        SourceServerUuid = ([Guid]$backup.ServerUuid).ToString('D')
        SourcePort = $backup.Port
        SourceDatabase = $backup.Database
        TargetServerUuid = $TargetServerUuid.ToString('D')
        TargetPort = $TargetPort
        TargetDatabase = $TargetDatabase
        DatabaseId = ([Guid]$backup.DatabaseId).ToString('D')
        Modules = $backup.Modules
        Phase = $backup.Phase
        WriterGeneration = $backup.WriterGeneration
        StorageFormatVersion = $backup.ReviewedStorageFormatVersion
        WriteAdmissionOpened = $backup.Phase -ceq 'Active'
        ManifestSha256 = $ReviewedManifestSha256.ToUpperInvariant()
        BackupSha256 = $backup.Sha256.ToUpperInvariant()
        Bytes = $backup.Bytes
        RestoredSha256 = $restoredSha
        VerifiedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    }
    $json = ConvertTo-Json -InputObject $receipt -Depth 4
    $pending = [IO.File]::Open($pendingProof, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $ownsPending = $true
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine)
        $pending.Write($bytes, 0, $bytes.Length)
        $pending.Flush($true)
    } finally { $pending.Dispose() }
    [IO.File]::Move($pendingProof, $proof)
    $ownsPending = $false
}
catch {
    $primaryFailure = $_
    if ($importStarted) { Write-Warning ('The explicit disposable target is retained for inspection: ' + $TargetDatabase + '.') }
    throw
}
finally {
    $cleanupFailed = $false
    foreach ($action in @(
        { Stop-OwnedProcess $lockProcess },
        { if ($manifestStream) { $manifestStream.Dispose() } },
        { if ($payloadStream) { $payloadStream.Dispose() } },
        { if ($credentialStream) { $credentialStream.Dispose() } },
        { if ($ownsPending) { [IO.File]::Delete($pendingProof) } }
    )) {
        try { & $action } catch { $cleanupFailed = $true }
    }
    if ($cleanupFailed) {
        if ($primaryFailure) { Write-Warning 'Standalone MySQL restore cleanup did not complete.' }
        else { throw 'Standalone MySQL restore cleanup did not complete.' }
    }
}
$json
