[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Seal','Plan','Upgrade','ImportFoundation','ImportFoundationBatches','ImportSnapshot','ImportSnapshotBatches','VerifySnapshotBatches','ImportReviewedBatches','VerifyReviewedBatches','VerifyRestoredBatches','VerifyRestoredSnapshot')][string]$Mode,
    [Parameter(Mandatory)][string]$Snapshot,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$Sha256,
    [string]$Source,
    [string]$WorkCopy,
    [string]$TargetConfig,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$OriginalSha256,
    [string]$OriginalSnapshot,
    [string]$TargetReview,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ReviewSha256,
    [string]$BackupDirectory,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$BackupManifestSha256,
    [string]$RestoreProof,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$RestoreProofSha256,
    [string]$MySqlBin,
    [string]$CredentialsFile
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$snapshotPath = [IO.Path]::GetFullPath($Snapshot)
$canonicalMode = $Mode -eq 'VerifyRestoredSnapshot'
$restoredMode = $canonicalMode -or $Mode -eq 'VerifyRestoredBatches'
$reviewedMode = $restoredMode -or $Mode -in @('ImportReviewedBatches','VerifyReviewedBatches')
if ($canonicalMode -and (!$MySqlBin -or !$CredentialsFile)) {
    throw 'Canonical restored verification requires the Windows MySQL bin and owner-only verification option file.'
}
if (!$canonicalMode -and ($MySqlBin -or $CredentialsFile)) {
    throw 'The MySQL bin and verification option file are only used by canonical restored verification.'
}
if ($restoredMode) {
    if (!$BackupDirectory -or !$BackupManifestSha256 -or !$RestoreProof -or !$RestoreProofSha256) {
        throw 'Restored verification requires a reviewed backup and standalone restore proof.'
    }
}
elseif ($BackupDirectory -or $BackupManifestSha256 -or $RestoreProof -or $RestoreProofSha256) {
    throw 'Recovery evidence is only used by restored verification.'
}
if ($reviewedMode) {
    if (!$TargetReview -or !$ReviewSha256 -or $TargetConfig -or $Sha256 -or $OriginalSha256 -or $Source -or $WorkCopy) {
        throw 'The reviewed modes use a target review file, its reviewed SHA-256 and the sealed paths.'
    }
}
elseif ($TargetReview -or $ReviewSha256) {
    throw 'A target review is only used by the reviewed import and verification modes.'
}
if (!$reviewedMode -and $Mode -ne 'Seal' -and (!$Sha256 -or $Source)) {
    throw 'This mode requires the sealed snapshot SHA-256.'
}
if ($OriginalSha256 -and $Mode -notin @('ImportFoundationBatches','ImportSnapshotBatches','VerifySnapshotBatches')) {
    throw 'The original seal SHA-256 is only used by batched import and verification.'
}
if ((!$reviewedMode -and $OriginalSnapshot -and ($Mode -notin @('ImportSnapshotBatches','VerifySnapshotBatches') -or !$OriginalSha256)) -or
    ($Mode -eq 'VerifySnapshotBatches' -and $OriginalSha256 -and !$OriginalSnapshot)) {
    throw 'Verification of a distinct original seal requires its path and reviewed SHA-256 together.'
}
$toolArguments = switch ($Mode) {
    'Seal' {
        if (!$Source -or $Sha256 -or $WorkCopy -or $TargetConfig) {
            throw 'Seal requires the SQLite source and a new snapshot destination.'
        }
        @('seal', '--source', [IO.Path]::GetFullPath($Source), '--snapshot', $snapshotPath)
    }
    'Plan' {
        if ($WorkCopy -or $TargetConfig) { throw 'Plan uses only a sealed snapshot and its SHA-256.' }
        @('plan', '--snapshot', $snapshotPath, '--sha256', $Sha256)
    }
    'Upgrade' {
        if (!$WorkCopy -or $TargetConfig) { throw 'Upgrade requires a new work-copy destination.' }
        @('upgrade', '--snapshot', $snapshotPath, '--sha256', $Sha256,
            '--work-copy', [IO.Path]::GetFullPath($WorkCopy))
    }
    { $reviewedMode } {
        $verb = switch ($Mode) {
            'ImportReviewedBatches' { 'import-reviewed-batches' }
            'VerifyReviewedBatches' { 'verify-reviewed-batches' }
            'VerifyRestoredBatches' { 'verify-restored-batches' }
            'VerifyRestoredSnapshot' { 'verify-restored-snapshot' }
        }
        @($verb, '--snapshot', $snapshotPath, '--target-review', [IO.Path]::GetFullPath($TargetReview),
            '--review-sha256', $ReviewSha256)
        if ($restoredMode) {
            @('--backup-directory', [IO.Path]::GetFullPath($BackupDirectory), '--backup-manifest-sha256', $BackupManifestSha256,
                '--restore-proof', [IO.Path]::GetFullPath($RestoreProof), '--restore-proof-sha256', $RestoreProofSha256)
        }
        if ($canonicalMode) {
            @('--mysql-bin', [IO.Path]::GetFullPath($MySqlBin), '--credentials-file', [IO.Path]::GetFullPath($CredentialsFile))
        }
        if ($OriginalSnapshot) { @('--original-snapshot', [IO.Path]::GetFullPath($OriginalSnapshot)) }
    }
    default {
        if (!$TargetConfig -or $WorkCopy) { throw 'Import and verification require an isolated MySQL target configuration.' }
        $verb = switch ($Mode) {
            'ImportFoundation' { 'import-foundation' }
            'ImportFoundationBatches' { 'import-foundation-batches' }
            'ImportSnapshot' { 'import-snapshot' }
            'ImportSnapshotBatches' { 'import-snapshot-batches' }
            'VerifySnapshotBatches' { 'verify-snapshot-batches' }
        }
        @($verb, '--snapshot', $snapshotPath, '--sha256', $Sha256,
            '--target-config', [IO.Path]::GetFullPath($TargetConfig))
        if ($OriginalSnapshot) { @('--original-snapshot', [IO.Path]::GetFullPath($OriginalSnapshot)) }
        if ($OriginalSha256) { @('--original-sha256', $OriginalSha256) }
    }
}

$repository = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath (Join-Path $repository 'Server')
try {
    & dotnet run --project ../Tool/LegacySqliteImport/Serve100.LegacySqliteImport.csproj -c Release -- @toolArguments
    exit $LASTEXITCODE
}
finally { Pop-Location }
