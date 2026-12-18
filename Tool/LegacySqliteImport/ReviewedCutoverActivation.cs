using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record CutoverActivationReport(string Format, string Outcome, string ApprovalSha256,
    CutoverCandidateProof Candidate, MySqlStorageActivationReport Storage);
internal sealed record ReviewedCutoverInput(string ApprovalSha256, ReviewedBatchTarget.Review Target, string NormalizedSnapshotPath,
    string? OriginalSnapshotPath, string BackupDirectory, string CandidateDirectory, string CandidateManifestSha256,
    ReviewedRestoreEvidence Recovery, string RestoredProofSha256, RestoredRowsVerificationReport Rows);

internal static class ReviewedCutoverActivation
{
    private sealed record Approval(string? Format, string? TargetReviewPath, string? TargetReviewSha256,
        string? NormalizedSnapshotPath, string? OriginalSnapshotPath, string? BackupDirectory, string? BackupManifestSha256,
        string? StandaloneRestoreProofPath, string? StandaloneRestoreProofSha256,
        string? RestoredSnapshotProofPath, string? RestoredSnapshotProofSha256, string? RestoredTargetReviewSha256,
        string? CandidateDirectory, string? CandidateManifestSha256);

    internal static async Task<CutoverActivationReport> ActivateAsync(string approvalPath, string approvalSha256,
        CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Reviewed S9A1 activation requires the Windows release candidate.");
        var approved = await ReadApprovalAsync(approvalPath, approvalSha256, token);
        var target = ReviewedBatchTarget.Connect(approved.Target);
        using var candidate = await ReviewedCandidateArtifact.OpenAsync(approved.CandidateDirectory, approved.CandidateManifestSha256, token);
        var rows = approved.Rows;
        var evidence = new MySqlReviewedActivationEvidence(approved.ApprovalSha256, rows.OriginalSha256, rows.NormalizedSha256,
            rows.MigrationId, rows.LedgerSha256, approved.Recovery.BackupSha256, approved.Recovery.StandaloneProofSha256,
            approved.RestoredProofSha256, candidate.Proof.ManifestSha256, candidate.Proof.HostAssemblySha256, candidate.Proof.PvfSha256);

        var activated = await SnapshotBatchImport.ActivateReviewedAsync(target, evidence, candidate,
            approved.NormalizedSnapshotPath, approved.OriginalSnapshotPath, approved.BackupDirectory,
            approved.Recovery.BackupManifestSha256, rows.Lineage, token);
        return new("S9A1-ReviewedCutoverActivation/v1", activated.Replayed ? "AlreadyActivated" : "Activated",
            approved.ApprovalSha256, candidate.Proof, activated);
    }

    internal static async Task<ReviewedCutoverInput> ReadApprovalAsync(string approvalPath, string approvalSha256, CancellationToken token)
    {
        string approvalSha = ReviewedRestoreEvidence.RequiredHash(approvalSha256);
        var approved = await ReviewedRestoreEvidence.ReadPinnedAsync<Approval>(approvalPath, approvalSha, token);
        if (approved.Format != "S9A1-CutoverApproval/v1" ||
            !Absolute(approved.TargetReviewPath) || !Absolute(approved.NormalizedSnapshotPath) ||
            approved.OriginalSnapshotPath is not null && !Absolute(approved.OriginalSnapshotPath) ||
            !Absolute(approved.BackupDirectory) || !Absolute(approved.StandaloneRestoreProofPath) ||
            !Absolute(approved.RestoredSnapshotProofPath) || !Absolute(approved.CandidateDirectory))
            throw new InvalidDataException("The reviewed cutover approval must identify all artifacts by absolute path.");

        string targetSha = ReviewedRestoreEvidence.RequiredHash(approved.TargetReviewSha256);
        string manifestSha = ReviewedRestoreEvidence.RequiredHash(approved.BackupManifestSha256);
        string standaloneSha = ReviewedRestoreEvidence.RequiredHash(approved.StandaloneRestoreProofSha256);
        string restoredSha = ReviewedRestoreEvidence.RequiredHash(approved.RestoredSnapshotProofSha256);
        string restoredTargetSha = ReviewedRestoreEvidence.RequiredHash(approved.RestoredTargetReviewSha256);
        string candidateSha = ReviewedRestoreEvidence.RequiredHash(approved.CandidateManifestSha256);
        var target = await ReviewedBatchTarget.ReadReviewAsync(approved.TargetReviewPath!, targetSha, token);
        if (target.Modules != MySqlReleaseInitialization.Manifest)
            throw new InvalidDataException("The activation target must match the published local-entry Host modules.");
        var recovery = await ReviewedRestoreEvidence.ReadAsync(approved.BackupDirectory!, manifestSha,
            approved.StandaloneRestoreProofPath!, standaloneSha, token);
        var restored = await ReviewedRestoreEvidence.ReadPinnedAsync<RestoredSnapshotVerificationReport>(
            approved.RestoredSnapshotProofPath!, restoredSha, token);
        var rows = MatchRecovery(recovery, restored, target, restoredTargetSha);
        return new(approvalSha, target, approved.NormalizedSnapshotPath!, approved.OriginalSnapshotPath,
            approved.BackupDirectory!, approved.CandidateDirectory!, candidateSha, recovery, restoredSha, rows);
    }

    internal static RestoredRowsVerificationReport MatchRecovery(ReviewedRestoreEvidence recovery,
        RestoredSnapshotVerificationReport restored, ReviewedBatchTarget.Review target, string restoredTargetSha)
    {
        var rows = restored.Rows;
        if (restored.Format != "S9A1-RestoredSnapshotVerification/v1" || restored.Outcome != "RestoredSnapshotVerified" ||
            restored.ComparisonProfile != ReviewedRestoreEvidence.ComparisonProfile || restored.CanonicalBytes != recovery.BackupBytes ||
            restored.CanonicalSha256 != recovery.BackupSha256 || rows is null ||
            rows.Format != "S9A1-RestoredRowsVerification/v1" || rows.Outcome != "RestoredRowsVerified" ||
            rows.Origin != recovery.Origin || rows.Target != recovery.Target ||
            rows.Origin != target.Identity ||
            rows.Modules != target.Modules || recovery.Modules != target.Modules ||
            rows.Phase != "Validated" || rows.WriterGeneration != 0 || rows.WriteAdmissionOpened || rows.Batches <= 0 ||
            rows.OriginalSha256 != target.OriginalSha256 || rows.NormalizedSha256 != target.NormalizedSha256 ||
            rows.Lineage is not ("SameSeal" or "ReproducedUpgrade") ||
            rows.Lineage == "SameSeal" && rows.OriginalSha256 != rows.NormalizedSha256 ||
            rows.BackupManifestSha256 != recovery.BackupManifestSha256 || rows.BackupSha256 != recovery.BackupSha256 ||
            rows.StandaloneProofSha256 != recovery.StandaloneProofSha256 || rows.TargetReviewSha256 != restoredTargetSha)
            throw new InvalidDataException("The same-lock recovery evidence differs from the reviewed target, seals or backup.");
        _ = ReviewedRestoreEvidence.RequiredHash(rows.MigrationId);
        _ = ReviewedRestoreEvidence.RequiredHash(rows.LedgerSha256);
        return rows;
    }

    private static bool Absolute(string? value) => !string.IsNullOrEmpty(value) && Path.IsPathFullyQualified(value);
}
