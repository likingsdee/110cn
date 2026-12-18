using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

internal static class ReviewedLegacyGmProducerTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("Reviewed legacy GM signer re-derives v31 provenance and exact Ready/Absent without a database connection", IssuesAsync);
    }

    private static async Task IssuesAsync()
    {
        using var files = await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(31, marked: true);
        string root = Path.GetDirectoryName(files.Source)!;
        string keyVariable = "S9A1_SYNTHETIC_GM_KEY_" + Guid.NewGuid().ToString("N");
        string noConnection = "S9A1_SYNTHETIC_NO_MYSQL_" + Guid.NewGuid().ToString("N");
        byte[] key = RandomNumberGenerator.GetBytes(32);
        const string modules = "foundation,local-entry";
        string template = new('D', 64);
        var historical = new LocalGmMailGrantCommand("local", 7, 110, 3, Guid.NewGuid(), "frozen committed");
        var pending = historical with { OperationId = Guid.NewGuid(), Reason = "S9A1 GM 工作台物品发放" };
        string receiptKey = $"gm-mail:{historical.OperationId:N}";
        string input = JsonSerializer.Serialize(new
        {
            Source = "LocalOperator", Version = "AuthorizedLocalGmMail/v1", historical.Account, historical.Character,
            historical.TemplateId, historical.Count, historical.OperationId, historical.Reason, ResourceHash = template
        });
        string result = JsonSerializer.Serialize(new LocalGmMailAuditResult(
            LocalMailboxRules.StableId($"mail:{historical.Character}:{receiptKey}"), historical.TemplateId, historical.Count, template));
        string receiptJson = JsonSerializer.Serialize(new Dictionary<string, LocalRewardReceipt>
        {
            [receiptKey] = new(receiptKey, input, result, 8)
        });
        files.Execute(files.Source, $"UPDATE local_entry_characters SET revision=9,receipts_json='{receiptJson.Replace("'", "''")}' WHERE id=7");
        string original = Hash(files.Source);
        var upgraded = await SourceWorkCopyUpgrade.UpgradeAsync(files.Source, original, files.Destination, default);
        string normalized = upgraded.Plan.SourceSha256;
        var origin = new BatchDatabaseIdentity(Guid.NewGuid(), 1, "reviewed_gm_origin", Guid.NewGuid());
        var target = new BatchDatabaseIdentity(Guid.NewGuid(), 2, "s9a1_test_" + Guid.NewGuid().ToString("N"), origin.DatabaseId);
        var (migration, ledger, batches) = await ExpectedLedgerAsync(files.Destination, original, normalized, origin);

        string approvalPath = Path.Combine(root, "pinned cutover.json");
        string reviewPath = Path.Combine(root, "pinned target.json");
        string restoredPath = Path.Combine(root, "pinned same-lock proof.json");
        string nativePath = Path.Combine(root, "pinned native proof.json");
        string backup = Directory.CreateDirectory(Path.Combine(root, "backup")).FullName;
        string payload = Path.Combine(backup, "backup.sql");
        File.WriteAllBytes(payload, [1, 2, 3]);
        string payloadHash = Hash(payload);
        string manifestPath = Path.Combine(backup, "manifest.json");
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Write(manifestPath, new
        {
            Format = "S9A1-MySqlBackup/v1", RecoveryMode = "FullSnapshot", ComparisonProfile = "mysqldump-primary-key/v1",
            origin.DatabaseId, origin.ServerUuid, ServerVersion = "8.4.13", origin.Port, origin.Database, Modules = modules,
            Phase = "Validated", WriterGeneration = 0L, StartedUtc = time, FinishedUtc = time,
            Payload = "backup.sql", Bytes = 3L, Sha256 = payloadHash
        });
        Write(nativePath, new
        {
            Format = "S9A1-MySqlStandaloneRestoreProof/v1", Outcome = "Verified", Verification = "ReviewedSnapshotAndCanonicalRedump",
            RecoveryMode = "FullSnapshot", ComparisonProfile = "mysqldump-primary-key/v1", SourceServerUuid = origin.ServerUuid,
            SourcePort = origin.Port, SourceDatabase = origin.Database, TargetServerUuid = target.ServerUuid, TargetPort = target.Port,
            TargetDatabase = target.Database, origin.DatabaseId, Modules = modules, Phase = "Validated", WriterGeneration = 0L,
            WriteAdmissionOpened = false, ManifestSha256 = Hash(manifestPath), BackupSha256 = payloadHash, Bytes = 3L,
            RestoredSha256 = payloadHash, VerifiedUtc = time
        });
        string candidate = CreateCandidate(root);
        string candidateSha = Hash(Path.Combine(candidate, "release-manifest.json"));
        var rows = new RestoredRowsVerificationReport("S9A1-RestoredRowsVerification/v1", "RestoredRowsVerified",
            origin, target, modules, "Validated", 0, false, migration, original, normalized, "ReproducedUpgrade", ledger,
            batches, Hash(manifestPath), payloadHash, Hash(nativePath), new string('F', 64));
        string approvalSha = PublishApproval(rows, files.Destination);
        string pvfPath = Path.Combine(root, "frozen old Script.pvf");
        File.WriteAllBytes(pvfPath, [0x50, 0x56, 0x46]);
        string pvf = Hash(pvfPath);
        string frozenPath = Path.Combine(root, "one frozen request.json");
        string freezeReviewPath = Path.Combine(root, "pinned freeze review.json");
        string oldRoot = Path.Combine(root, "historic runtime never opened");
        string oldDatabase = Path.Combine(oldRoot, "runtime", "next-local.db");
        string sourceIdentity = Digest(Encoding.UTF8.GetBytes(oldRoot + "\n" + oldDatabase + "\n" + pvf));
        byte[] web = JsonSerializer.SerializeToUtf8Bytes(new
        {
            CharacterId = pending.Character, pending.TemplateId, pending.Count, RequestId = pending.OperationId, SourceIdentity = sourceIdentity
        });
        var freeze = new FreezeFixture("S9A1-LegacyGmFreezeReview/v1", LegacyGmIntentKind.WebRequest, pending.OperationId,
            original, Digest(web), pending.TemplateId, template, pvfPath, pvf, oldRoot, oldDatabase, sourceIdentity);
        Write(freezeReviewPath, freeze);
        File.WriteAllBytes(frozenPath, web);
        await Reject(() => Issue(), "32-byte");
        Environment.SetEnvironmentVariable(keyVariable, Convert.ToHexString(key));
        try
        {
            var absent = await Issue();
            Check(absent.Binding.ClosedDisposition == LegacyGmClosedDisposition.Absent && absent.HasValidShape() &&
                absent.Authentic(web, key) && absent.Binding.ApprovalSha256 == approvalSha && absent.Binding.FreezeReviewSha256 == Hash(freezeReviewPath) &&
                absent.Binding.OriginalSha256 == original && absent.Binding.NormalizedSha256 == normalized && absent.Binding.MigrationId == migration &&
                absent.Binding.LedgerSha256 == ledger && absent.Binding.Batches == batches && absent.Binding.SourcePvfSha256 == pvf,
                "Offline web proof did not authenticate the exact reviewed closed snapshot");
            Check(await Issue() == absent, "Reissued evidence changed");
            await Reject(() => Issue(freezePin: new('9', 64)), "reviewed SHA-256");
            Write(freezeReviewPath, freeze with { LegacyWebRoot = oldRoot + " alias" });
            await Reject(() => Issue(), "web source identity");
            Write(freezeReviewPath, freeze with { TemplateId = 111 });
            await Reject(() => Issue(), "frozen intent");
            Write(freezeReviewPath, freeze);
            File.WriteAllBytes(frozenPath, [.. web, (byte)' ']);
            await Reject(() => Issue(), "frozen intent");
            File.WriteAllBytes(frozenPath, web);
            File.WriteAllBytes(pvfPath, [0x50, 0x56, 0x47]);
            await Reject(() => Issue(), "PVF");
            File.WriteAllBytes(pvfPath, [0x50, 0x56, 0x46]);
            approvalSha = PublishApproval(rows with { LedgerSha256 = new('9', 64) }, files.Destination);
            await Reject(() => Issue(), "approved ledger");
            string unrelated = Path.Combine(root, "unrelated normalized.db");
            File.Copy(files.Destination, unrelated);
            files.Execute(unrelated, "INSERT INTO foundation_state VALUES('unrelated','different valid snapshot')");
            approvalSha = PublishApproval(rows with { NormalizedSha256 = Hash(unrelated) }, unrelated);
            await Reject(() => Issue(), "reproduced published upgrade");
            File.Delete(unrelated);
            approvalSha = PublishApproval(rows, files.Destination);

            byte[] mail = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Intent = historical, State = "Delivered", Created = time, ResourceHash = template, Result = "synthetic audit"
            });
            File.WriteAllBytes(frozenPath, mail);
            Write(freezeReviewPath, freeze with
            {
                Kind = LegacyGmIntentKind.MailOutbox, OperationId = historical.OperationId, FrozenJsonSha256 = Digest(mail),
                LegacyWebRoot = null, LegacySqlitePath = null, LegacyWebSourceIdentity = null
            });
            var ready = await Issue();
            Check(ready.Binding.ClosedDisposition == LegacyGmClosedDisposition.Ready && ready.Authentic(mail, key) &&
                ready.Binding.LedgerRowsSha256 == absent.Binding.LedgerRowsSha256 && ready.OperationId == historical.OperationId,
                "Historical receipt was not preserved in the signed disposition");

            byte[] orphan = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Intent = pending, State = "Delivered", Created = time, ResourceHash = template, Result = "unproved result"
            });
            File.WriteAllBytes(frozenPath, orphan);
            Write(freezeReviewPath, freeze with
            {
                Kind = LegacyGmIntentKind.MailOutbox, FrozenJsonSha256 = Digest(orphan),
                LegacyWebRoot = null, LegacySqlitePath = null, LegacyWebSourceIdentity = null
            });
            await Reject(() => Issue(), "historical absence");
            Check(Hash(files.Source) == original && Hash(files.Destination) == normalized && !Directory.Exists(oldRoot) &&
                Environment.GetEnvironmentVariable(noConnection) is null, "Signing used historical live paths or changed either seal");
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyVariable, null);
            CryptographicOperations.ZeroMemory(key);
        }

        Task<LegacyGmReviewedProof> Issue(string? freezePin = null) =>
            ReviewedLegacyGmProducer.IssueAsync(approvalPath, approvalSha, freezeReviewPath, freezePin ?? Hash(freezeReviewPath),
                frozenPath, keyVariable, default);

        string PublishApproval(RestoredRowsVerificationReport rowProof, string normalizedPath)
        {
            Write(reviewPath, new
            {
                Format = "S9A1-ReviewedBatchTarget/v1", origin.ServerUuid, origin.Port, origin.Database, origin.DatabaseId,
                Modules = modules, rowProof.OriginalSha256, rowProof.NormalizedSha256, User = "synthetic", ConnectionVariable = noConnection
            });
            Write(restoredPath, new RestoredSnapshotVerificationReport("S9A1-RestoredSnapshotVerification/v1", "RestoredSnapshotVerified",
                rowProof, "mysqldump-primary-key/v1", payloadHash, 3));
            Write(approvalPath, new
            {
                Format = "S9A1-CutoverApproval/v1", TargetReviewPath = reviewPath, TargetReviewSha256 = Hash(reviewPath),
                NormalizedSnapshotPath = normalizedPath, OriginalSnapshotPath = files.Source, BackupDirectory = backup,
                BackupManifestSha256 = Hash(manifestPath), StandaloneRestoreProofPath = nativePath, StandaloneRestoreProofSha256 = Hash(nativePath),
                RestoredSnapshotProofPath = restoredPath, RestoredSnapshotProofSha256 = Hash(restoredPath),
                RestoredTargetReviewSha256 = rowProof.TargetReviewSha256, CandidateDirectory = candidate, CandidateManifestSha256 = candidateSha
            });
            return Hash(approvalPath);
        }
    }

    private sealed record FreezeFixture(string Format, LegacyGmIntentKind Kind, Guid OperationId, string OriginalSha256,
        string FrozenJsonSha256, uint TemplateId, string TemplateResourceHash, string SourcePvfPath, string SourcePvfSha256,
        string? LegacyWebRoot, string? LegacySqlitePath, string? LegacyWebSourceIdentity);

    private static async Task<(string Migration, string Ledger, long Batches)> ExpectedLedgerAsync(string path, string original,
        string normalized, BatchDatabaseIdentity origin)
    {
        using var source = await SealedSqliteSnapshot.OpenAsync(path, normalized, default);
        using var spool = SnapshotSpool.Create();
        var plan = await SourceSnapshotPlanner.ReadSnapshotIntoAsync(source, spool, default);
        var order = spool.Complete(plan);
        string preimage = string.Join('\n', "s9a1-snapshot-batches-v1", origin.ServerUuid.ToString("N"), origin.Database,
            origin.DatabaseId.ToString("N"), plan.FormatVersion.ToString(CultureInfo.InvariantCulture), original, normalized,
            string.Join(',', plan.Modules.Select(module => module.Name)),
            string.Join('\n', plan.Tables.Select(table => $"{table.Name}:{table.Rows.ToString(CultureInfo.InvariantCulture)}:{table.Sha256}")));
        byte[] migration = SHA256.HashData(Encoding.UTF8.GetBytes(preimage));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("S9A1-ImportLedger/v1\n"u8);
        hash.AppendData(migration);
        hash.AppendData(Convert.FromHexString(normalized));
        long batches = 0;
        foreach (var batch in spool.ReadBatches(order, default))
        {
            hash.AppendData(batch.Table.Digest(default));
            batches++;
        }
        return (Convert.ToHexString(migration), Convert.ToHexString(hash.GetHashAndReset()), batches);
    }

    private static string CreateCandidate(string root)
    {
        string candidate = Directory.CreateDirectory(Path.Combine(root, "synthetic candidate")).FullName;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Serve100.Host.dll"] = "synthetic Host",
            ["Serve100.Host.exe"] = "synthetic apphost",
            ["Serve100.Host.deps.json"] = """{"libraries":{"MySqlConnector/2.6.2":{}}}""",
            ["Data/Pvf/Script.pvf"] = "different approved candidate PVF",
            ["Licenses/MySqlConnector-MIT.txt"] = "synthetic license fixture",
            ["config/server.json"] = """{"Storage":{"Provider":"MySql"}}""",
            ["config/local.example.json"] = """
                {"Storage":{"MySql":{"Database":"","ServerUuid":"","DatabaseId":"",
                "ConnectionStringEnvironmentVariable":"S9A1_MYSQL_RUNTIME_CONNECTION",
                "MaintenanceConnectionStringEnvironmentVariable":"S9A1_MYSQL_MAINTENANCE_CONNECTION"}}}
                """
        };
        foreach (var (name, data) in entries)
        {
            string path = Path.Combine(candidate, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, data);
        }
        Write(Path.Combine(candidate, "release-manifest.json"), new
        {
            Schema = 1, Rid = "win-x64", SelfContained = true, SourceCommit = new string('a', 40), SourceDigest = new string('B', 64),
            BuildId = Guid.NewGuid().ToString("N"), SourceDirty = false, StorageProvider = "MySql",
            InitialAccountPolicy = "release-local-account/v1",
            Files = entries.Select(entry => new { Path = entry.Key, Bytes = Encoding.UTF8.GetByteCount(entry.Value), SHA256 = Hash(Path.Combine(candidate, entry.Key)) })
        });
        return candidate;
    }

    private static async Task Reject<T>(Func<Task<T>> run, string reason)
    {
        try { _ = await run(); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException &&
            error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected rejection containing {reason}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Write<T>(string path, T value) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value));
    private static string Hash(string path) => Digest(File.ReadAllBytes(path));
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
