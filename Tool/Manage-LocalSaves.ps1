# Native backup/restore scripts remain authoritative. This entry only selects
# the reviewed local configuration and an isolated, explicitly named target.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][ValidateSet('Backup','Rehearse')][string]$Mode,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ReviewedProfileSha256,
    [ValidatePattern('\A[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z')][string]$BackupId,
    [ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ReviewedManifestSha256,
    [switch]$DryRun
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)

function Assert-SavePath([string]$Path,[bool]$Directory) {
    if (![IO.Path]::IsPathRooted($Path)) { throw 'Save maintenance requires absolute paths.' }
    $item=Get-Item -LiteralPath $Path
    if ($item.PSIsContainer -ne $Directory) { throw 'Save maintenance file type differs.' }
    for ($current=$item.FullName;$current;$current=[IO.Path]::GetDirectoryName($current)) {
        if ([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) { throw 'Save maintenance does not accept reparse paths.' }
    }
    return $item.FullName
}
function Assert-SavePrivate([string]$Path) {
    $item=Get-Item -LiteralPath $Path
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {$owner=$identity.User} finally {$identity.Dispose()}
    $acl=if($PSVersionTable.PSEdition -eq 'Desktop'){$item.GetAccessControl()}else{[IO.FileSystemAclExtensions]::GetAccessControl($item)}
    $other=@($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | Where-Object {$_.AccessControlType -eq 'Allow' -and $_.IdentityReference -ne $owner})
    if($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $owner -or $other.Count -ne 0){throw 'Save backup directories and credential files must be owner-only.'}
}
function New-SavePrivateDirectory([string]$Path) {
    if(Test-Path -LiteralPath $Path){$null=Assert-SavePath $Path $true;Assert-SavePrivate $Path;return}
    $null=Assert-SavePath ([IO.Path]::GetDirectoryName($Path)) $true
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {$owner=$identity.User} finally {$identity.Dispose()}
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetOwner($owner);$acl.SetAccessRuleProtection($true,$false)
    $inherit=[Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [Security.AccessControl.InheritanceFlags]::ObjectInherit
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner,[Security.AccessControl.FileSystemRights]::FullControl,$inherit,[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
    if($PSVersionTable.PSEdition -eq 'Desktop'){$null=[IO.Directory]::CreateDirectory($Path,$acl)}else{$null=[IO.FileSystemAclExtensions]::CreateDirectory($acl,$Path)}
    Assert-SavePrivate $Path
}

$Root=Assert-SavePath ([IO.Path]::GetFullPath($Root).TrimEnd('\','/')) $true
if(!(Test-Path -LiteralPath (Join-Path $Root 'Tool/Local-Run.ps1'))){throw 'Local save management requires the source launcher tools.'}
$profilePath=Assert-SavePath (Join-Path $Root 'Server/config/save-management.local.json') $false
if((Get-Item -LiteralPath $profilePath).Length -gt 65536 -or (Get-FileHash -LiteralPath $profilePath -Algorithm SHA256).Hash -ine $ReviewedProfileSha256){throw 'The maintenance configuration changed. Review it again.'}
$profile=[IO.File]::ReadAllText($profilePath) | ConvertFrom-Json
if($profile.Format -cne 'S9A1-LocalSaveManagement/v1'){throw 'Unsupported local save maintenance configuration.'}
$bin=Assert-SavePath $profile.MySqlBin $true
$null=Assert-SavePath (Join-Path $bin 'mysql.exe') $false
$null=Assert-SavePath (Join-Path $bin 'mysqldump.exe') $false
. (Join-Path $PSScriptRoot 'Build-LocalCandidate.ps1') -Root $Root
$source=Get-LocalCandidateMySqlTarget $Root
if($source.Modules -cne 'foundation,local-entry'){throw 'The save entry requires a configured local account database.'}
$backupRoot=Join-Path $Root 'Work/SaveBackups'
$target=$null;$backupDirectory=$null;$credential=$null
if($Mode -eq 'Backup'){
    $credential=Assert-SavePath $profile.BackupCredentialsFile $false;Assert-SavePrivate $credential
}else{
    if(!$BackupId -or !$ReviewedManifestSha256){throw 'Select one reviewed full snapshot for rehearsal.'}
    $target=$profile.Rehearsal
    $targetUuid=[Guid]::Empty;$targetPort=0
    if(!$target -or ![Guid]::TryParseExact($target.ServerUuid,'D',[ref]$targetUuid) -or $targetUuid -eq [Guid]::Empty -or
        ![int]::TryParse([string]$target.Port,[ref]$targetPort) -or $targetPort -lt 1 -or $targetPort -gt 65535 -or
        $target.Database -cnotmatch '\As9a1_test_[a-f0-9]{32}\z' -or
        ($targetUuid -eq $source.ServerUuid -and $targetPort -eq $source.Port -and $target.Database -ceq $source.Database)){
        throw 'Rehearsal requires an explicit isolated test target different from the player database.'
    }
    $credential=Assert-SavePath $target.CredentialsFile $false;Assert-SavePrivate $credential
    $backupDirectory=Assert-SavePath (Join-Path $backupRoot $BackupId) $true
    $manifestPath=Assert-SavePath (Join-Path $backupDirectory 'manifest.json') $false
    if((Get-Item -LiteralPath $manifestPath).Length -gt 65536 -or (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -ine $ReviewedManifestSha256){throw 'The selected snapshot changed. Select it again.'}
    $manifest=[IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    if($manifest.Format -cne 'S9A1-MySqlBackup/v1' -or $manifest.RecoveryMode -cne 'FullSnapshot' -or
        $manifest.ComparisonProfile -cne 'mysqldump-primary-key/v2' -or $manifest.Payload -cne 'backup.sql' -or
        [Guid]$manifest.DatabaseId -ne $source.DatabaseId -or [Guid]$manifest.ServerUuid -ne $source.ServerUuid -or
        $manifest.Database -cne $source.Database -or $manifest.Port -ne $source.Port -or $manifest.Modules -cne $source.Modules){
        throw 'The snapshot does not belong to the configured local player database.'
    }
}
if($DryRun){
    [ordered]@{Mode=$Mode;DryRun=$true;SourceDatabase=$source.Database;SourceDatabaseId=$source.DatabaseId.ToString('D');SourcePort=$source.Port;BackupRoot=$backupRoot;TargetDatabase=$(if($target){$target.Database}else{$null});TargetPort=$(if($target){$targetPort}else{$null});ChangesCurrentSave=$false} | ConvertTo-Json -Compress
    return
}

# Same lock identity as Local-Run.ps1: a competing start/stop cannot race the
# user's operation. The database maintenance lock additionally excludes writers.
$work=Join-Path $Root 'Work';[void][IO.Directory]::CreateDirectory($work)
$null=Assert-SavePath $work $true
$lockDirectory=Join-Path $work 'LocalRun';[void][IO.Directory]::CreateDirectory($lockDirectory)
$null=Assert-SavePath $lockDirectory $true
$next=Join-Path $Root 'Server'
$sha=[Security.Cryptography.SHA256]::Create()
try{$key=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($next.ToLowerInvariant()))).Replace('-','')}finally{$sha.Dispose()}
$lock=$null
try{
    $lock=[IO.File]::Open((Join-Path $lockDirectory ($key+'.lock')),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    New-SavePrivateDirectory $backupRoot
    if((Get-FileHash -LiteralPath $profilePath -Algorithm SHA256).Hash -ine $ReviewedProfileSha256){throw 'The maintenance configuration changed while acquiring the launcher lock.'}
    if($Mode -eq 'Backup'){
        $id=[DateTime]::Now.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N')
        $destination=Join-Path $backupRoot $id
        $null=& (Join-Path $PSScriptRoot 'Backup-MySql.ps1') -MySqlBin $bin -CredentialsFile $credential -Port $source.Port -ServerUuid $source.ServerUuid -Database $source.Database -DatabaseId $source.DatabaseId -Destination $destination -DeterministicRehearsal -PortableTriggers
        [ordered]@{Mode='Backup';BackupId=$id;Directory=$destination;ChangesCurrentSave=$false} | ConvertTo-Json -Compress
    }else{
        $proof=Join-Path $backupDirectory ('rehearsal-'+[Guid]::NewGuid().ToString('N')+'.json')
        $null=& (Join-Path $PSScriptRoot 'Restore-MySqlStandalone.ps1') -MySqlBin $bin -CredentialsFile $credential -TargetServerUuid $targetUuid -TargetPort $targetPort -TargetDatabase $target.Database -BackupDirectory $backupDirectory -ReviewedManifestSha256 $ReviewedManifestSha256 -ProofPath $proof
        if(!(Test-Path -LiteralPath $proof)){throw 'The rehearsal did not produce a verified restore receipt.'}
        [ordered]@{Mode='Rehearse';TargetDatabase=$target.Database;TargetPort=$targetPort;ProofPath=$proof;ChangesCurrentSave=$false} | ConvertTo-Json -Compress
    }
}finally{if($lock){$lock.Dispose()}}
