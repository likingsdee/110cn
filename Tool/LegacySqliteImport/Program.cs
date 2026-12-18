using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Serve100.LegacySqliteImport;

bool plan = args.Length == 5 && args[0] == "plan";
bool seal = args.Length == 5 && args[0] == "seal" && args[1] == "--source" && args[3] == "--snapshot";
bool import = args.Length == 7 && args[0] is "import-foundation" or "import-snapshot" && args[5] == "--target-config";
bool batched = args.Length is 7 or 9 && args[0] is "import-foundation-batches" or "import-snapshot-batches" && args[5] == "--target-config"
    && (args.Length == 7 || args[7] == "--original-sha256");
bool verify = args.Length == 7 && args[0] == "verify-snapshot-batches" && args[5] == "--target-config";
bool lineage = args.Length == 11 && args[0] is "import-snapshot-batches" or "verify-snapshot-batches"
    && args[5] == "--target-config" && args[7] == "--original-snapshot" && args[9] == "--original-sha256";
bool reviewed = args.Length is 7 or 9 && args[0] is "import-reviewed-batches" or "verify-reviewed-batches"
    && args[1] == "--snapshot" && args[3] == "--target-review" && args[5] == "--review-sha256"
    && (args.Length == 7 || args[7] == "--original-snapshot");
bool restoredRows = args.Length is 15 or 17 && args[0] == "verify-restored-batches" &&
    (args.Length == 15 || args[15] == "--original-snapshot");
bool restoredSnapshot = args.Length is 19 or 21 && args[0] == "verify-restored-snapshot" &&
    args[15] == "--mysql-bin" && args[17] == "--credentials-file" &&
    (args.Length == 19 || args[19] == "--original-snapshot");
bool restored = (restoredRows || restoredSnapshot) &&
    args[1] == "--snapshot" && args[3] == "--target-review" && args[5] == "--review-sha256" &&
    args[7] == "--backup-directory" && args[9] == "--backup-manifest-sha256" &&
    args[11] == "--restore-proof" && args[13] == "--restore-proof-sha256";
bool candidate = args.Length == 5 && args[0] == "verify-cutover-candidate" &&
    args[1] == "--candidate" && args[3] == "--manifest-sha256";
bool activation = args.Length == 5 && args[0] == "activate-reviewed-import" &&
    args[1] == "--approval" && args[3] == "--approval-sha256";
bool signLegacyGm = args.Length == 13 && args[0] == "sign-reviewed-legacy-gm" &&
    args[1] == "--approval" && args[3] == "--approval-sha256" && args[5] == "--freeze-review" &&
    args[7] == "--freeze-review-sha256" && args[9] == "--frozen" && args[11] == "--key-env";
bool upgrade = args.Length == 7 && args[0] == "upgrade" && args[5] == "--work-copy";
if (!seal && !reviewed && !restored && !candidate && !activation && !signLegacyGm &&
    ((!plan && !import && !batched && !verify && !lineage && !upgrade) ||
    args[1] != "--snapshot" || args[3] != "--sha256"))
{
    Console.Error.WriteLine("Usage: Serve100.LegacySqliteImport plan --snapshot <absolute-path> --sha256 <expected-sha256>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport seal --source <absolute-SQLite-path> --snapshot <new-absolute-path>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport upgrade --snapshot <absolute-path> --sha256 <expected-sha256> --work-copy <new-absolute-path>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport import-foundation --snapshot <absolute-path> --sha256 <expected-sha256> --target-config <absolute-path>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport import-foundation-batches --snapshot <absolute-path> --sha256 <expected-sha256> --target-config <absolute-path> [--original-sha256 <sealed-source-sha256>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport import-snapshot --snapshot <absolute-path> --sha256 <expected-sha256> --target-config <absolute-path>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport import-snapshot-batches --snapshot <absolute-path> --sha256 <expected-sha256> --target-config <absolute-path> [[--original-snapshot <absolute-path>] --original-sha256 <sealed-source-sha256>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport verify-snapshot-batches --snapshot <absolute-path> --sha256 <expected-sha256> --target-config <absolute-path> [--original-snapshot <absolute-path> --original-sha256 <sealed-source-sha256>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport import-reviewed-batches|verify-reviewed-batches --snapshot <absolute-path> --target-review <absolute-path> --review-sha256 <expected-sha256> [--original-snapshot <absolute-path>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport verify-restored-batches --snapshot <absolute-path> --target-review <absolute-path> --review-sha256 <expected-sha256> --backup-directory <absolute-path> --backup-manifest-sha256 <expected-sha256> --restore-proof <absolute-path> --restore-proof-sha256 <expected-sha256> [--original-snapshot <absolute-path>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport verify-restored-snapshot --snapshot <absolute-path> --target-review <absolute-path> --review-sha256 <expected-sha256> --backup-directory <absolute-path> --backup-manifest-sha256 <expected-sha256> --restore-proof <absolute-path> --restore-proof-sha256 <expected-sha256> --mysql-bin <absolute-path> --credentials-file <absolute-path> [--original-snapshot <absolute-path>]");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport verify-cutover-candidate --candidate <absolute-path> --manifest-sha256 <expected-sha256>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport activate-reviewed-import --approval <absolute-path> --approval-sha256 <approved-sha256>");
    Console.Error.WriteLine("       Serve100.LegacySqliteImport sign-reviewed-legacy-gm --approval <absolute-path> --approval-sha256 <approved-sha256> --freeze-review <absolute-path> --freeze-review-sha256 <reviewed-sha256> --frozen <absolute-path> --key-env <environment-variable>");
    return 2;
}

using var cancelled = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancelled.Cancel(); };
Console.CancelKeyPress += cancel;
try
{
    using var scratch = candidate ? null : ProtectedSqliteWorkspace.InitializeForProcess();
    object report;
    if (seal)
        report = await SourceSnapshotSeal.SealAsync(args[2], args[4], cancelled.Token);
    else if (plan)
        report = await SourceSnapshotPlanner.BuildAsync(args[2], args[4], cancelled.Token);
    else if (upgrade)
        report = await SourceWorkCopyUpgrade.UpgradeAsync(args[2], args[4], args[6], cancelled.Token);
    else if (restored)
    {
        var evidence = await ReviewedRestoreEvidence.ReadAsync(args[8], args[10], args[12], args[14], cancelled.Token);
        var review = await ReviewedBatchTarget.ReadAsync(args[4], args[6], cancelled.Token);
        if (restoredSnapshot)
        {
            var redump = new NativeCanonicalRedump(args[16], args[18], review.User, review.NativeHost, evidence);
            report = await SnapshotBatchImport.VerifyRestoredSnapshotAsync(evidence, args[2], review.NormalizedSha256,
                review.OriginalSha256, review.Factory, review.DatabaseId, redump.DumpAsync, cancelled.Token,
                args.Length == 21 ? args[20] : null, review);
        }
        else
            report = await SnapshotBatchImport.VerifyRestoredReviewedAsync(review, evidence, args[2],
                args.Length == 17 ? args[16] : null, cancelled.Token);
    }
    else if (candidate)
    {
        using var artifact = await ReviewedCandidateArtifact.OpenAsync(args[2], args[4], cancelled.Token);
        report = artifact.Proof;
    }
    else if (activation)
        report = await ReviewedCutoverActivation.ActivateAsync(args[2], args[4], cancelled.Token);
    else if (signLegacyGm)
    {
        report = await ReviewedLegacyGmProducer.IssueAsync(args[2], args[4], args[6], args[8], args[10], args[12], cancelled.Token);
        scratch?.Dispose();
    }
    else if (reviewed)
    {
        var review = await ReviewedBatchTarget.ReadAsync(args[4], args[6], cancelled.Token);
        string? originalSnapshot = args.Length == 9 ? args[8] : null;
        report = args[0] == "import-reviewed-batches"
            ? await SnapshotBatchImport.ImportReviewedAsync(review, args[2], originalSnapshot, cancelled.Token)
            : await SnapshotBatchImport.VerifyReviewedAsync(review, args[2], originalSnapshot, cancelled.Token);
    }
    else
    {
        var target = await RehearsalTarget.ReadAsync(args[6], cancelled.Token);
        string? originalSha256 = args.Length switch { 9 => args[8], 11 => args[10], _ => null };
        string? originalSnapshot = lineage ? args[8] : null;
        report = args[0] switch
        {
            "import-foundation" => await FoundationRehearsal.ImportAsync(args[2], args[4], target.Factory, target.DatabaseId, cancelled.Token),
            "import-foundation-batches" => await FoundationBatchImport.ImportAsync(args[2], args[4],
                originalSha256, target.Factory, target.DatabaseId, cancelled.Token),
            "import-snapshot-batches" => await SnapshotBatchImport.ImportAsync(args[2], args[4],
                originalSha256, target.Factory, target.DatabaseId, cancelled.Token, originalSnapshot),
            "verify-snapshot-batches" => await SnapshotBatchImport.VerifyAsync(args[2], args[4],
                originalSha256, target.Factory, target.DatabaseId, cancelled.Token, originalSnapshot),
            _ => await SnapshotRehearsal.ImportAsync(args[2], args[4], target.Factory, target.DatabaseId, cancelled.Token)
        };
    }
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
{
    Console.Error.WriteLine("Migration command cancelled.");
    return 130;
}
catch (MySqlException error)
{
    Console.Error.WriteLine($"MySQL rehearsal failed (error {error.Number}).");
    return 1;
}
catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException
    or IOException or UnauthorizedAccessException or SqliteException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally { Console.CancelKeyPress -= cancel; }
