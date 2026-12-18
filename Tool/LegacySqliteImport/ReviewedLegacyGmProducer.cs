using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal static class ReviewedLegacyGmProducer
{
    private sealed record FreezeReview(string Format, LegacyGmIntentKind Kind, Guid OperationId, string OriginalSha256,
        string FrozenJsonSha256, uint TemplateId, string TemplateResourceHash, string SourcePvfPath, string SourcePvfSha256,
        string? LegacyWebRoot, string? LegacySqlitePath, string? LegacyWebSourceIdentity);

    internal static async Task<LegacyGmReviewedProof> IssueAsync(string approvalPath, string approvalSha256, string freezeReviewPath,
        string freezeReviewSha256, string frozenPath, string keyEnvironment, CancellationToken token)
    {
        if (keyEnvironment.Length is < 1 or > 128 || !keyEnvironment.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException("Use an explicit environment variable for the 32-byte legacy GM signing key.");
        string? configuredKey = Environment.GetEnvironmentVariable(keyEnvironment);
        if (configuredKey is not { Length: 64 } || !configuredKey.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A 32-byte hex legacy GM signing key is required in the selected environment variable.");
        byte[] key = Convert.FromHexString(configuredKey);
        try
        {
            string freezeSha = ReviewedRestoreEvidence.RequiredHash(freezeReviewSha256);
            var freeze = await ReviewedRestoreEvidence.ReadPinnedAsync<FreezeReview>(freezeReviewPath, freezeSha, token,
                LegacyGmReviewedProof.StrictJson);
            if (freeze.Format != "S9A1-LegacyGmFreezeReview/v1" ||
                freeze.Kind is not (LegacyGmIntentKind.WebRequest or LegacyGmIntentKind.MailOutbox) ||
                freeze.OperationId == Guid.Empty || freeze.TemplateId == 0 ||
                !LegacyGmReviewedProof.IsDigest(freeze.OriginalSha256) || !LegacyGmReviewedProof.IsDigest(freeze.FrozenJsonSha256) ||
                !LegacyGmReviewedProof.IsDigest(freeze.TemplateResourceHash) || !LegacyGmReviewedProof.IsDigest(freeze.SourcePvfSha256) ||
                string.IsNullOrWhiteSpace(freeze.SourcePvfPath))
                throw new InvalidDataException("The pinned legacy GM freeze review is incomplete.");
            ValidateWebIdentity(freeze);
            var frozen = await ReadFrozenAsync(frozenPath, freeze, token);
            await VerifyPvfAsync(freeze, token);

            var approved = await ReviewedCutoverActivation.ReadApprovalAsync(approvalPath, approvalSha256, token);
            if (freeze.OriginalSha256 != approved.Rows.OriginalSha256)
                throw new InvalidDataException("The freeze review identifies a different original SQLite seal.");
            using var candidate = await ReviewedCandidateArtifact.OpenAsync(approved.CandidateDirectory, approved.CandidateManifestSha256, token);
            using var source = await SealedSqliteSnapshot.OpenAsync(approved.NormalizedSnapshotPath, approved.Rows.NormalizedSha256, token);
            var (original, lineage) = await SnapshotBatchImport.VerifyLineageAsync(source, approved.Rows.OriginalSha256,
                approved.OriginalSnapshotPath, token);
            if (lineage != approved.Rows.Lineage)
                throw new InvalidDataException("The reproduced SQLite lineage differs from the approved restore.");

            using var spool = SnapshotSpool.Create();
            var (_, batches) = await SnapshotBatchImport.PrepareAsync(source, original, approved.Target.Identity, spool, token);
            var (disposition, ledgerRows) = ReadExpectedFacts(batches, approved.Rows, frozen, freeze.TemplateResourceHash, token);
            await source.VerifyAsync(token);
            candidate.RequireCurrentPaths(token);
            token.ThrowIfCancellationRequested();
            var target = approved.Target.Identity;
            var binding = new LegacyGmReviewedBinding(target.DatabaseId, target.ServerUuid, target.Port, target.Database,
                approved.Rows.Modules, original, source.Sha256, freeze.SourcePvfSha256, freeze.LegacyWebSourceIdentity,
                freeze.TemplateResourceHash, freezeSha, approved.ApprovalSha256, approved.Rows.MigrationId, approved.Rows.LedgerSha256,
                ledgerRows, approved.Rows.Batches, disposition);
            var proof = new LegacyGmReviewedProof(2, freeze.Kind, freeze.OperationId, binding, freeze.FrozenJsonSha256, "");
            proof = proof with { AuthenticationTag = Convert.ToHexString(HMACSHA256.HashData(key, proof.SignedBytes())) };
            if (!proof.HasValidShape())
                throw new InvalidDataException("The verified historical facts cannot be represented as a v2 GM proof.");
            return proof;
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException)
        {
            throw new InvalidDataException("The frozen intent or mapped historical GM evidence is malformed or ambiguous.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void ValidateWebIdentity(FreezeReview freeze)
    {
        if (freeze.Kind == LegacyGmIntentKind.MailOutbox)
        {
            if (freeze.LegacyWebRoot is not null || freeze.LegacySqlitePath is not null || freeze.LegacyWebSourceIdentity is not null)
                throw new InvalidDataException("An outbox freeze review cannot claim a legacy web source identity.");
            return;
        }

        if (!IsHistoricalPath(freeze.LegacyWebRoot) || !IsHistoricalPath(freeze.LegacySqlitePath) ||
            !LegacyGmReviewedProof.IsDigest(freeze.LegacyWebSourceIdentity))
            throw new InvalidDataException("The legacy web source identity requires its exact original paths.");
        string text = string.Join('\n', freeze.LegacyWebRoot, freeze.LegacySqlitePath, freeze.SourcePvfSha256);
        string derived = Convert.ToHexString(SHA256.HashData(LegacyGmIntentFacts.StrictUtf8.GetBytes(text)));
        if (derived != freeze.LegacyWebSourceIdentity)
            throw new InvalidDataException("The legacy web source identity differs from the captured paths and PVF.");
    }

    private static bool IsHistoricalPath(string? value) => value is { Length: > 0 and <= 4096 } &&
        !value.Any(char.IsControl) && (Path.IsPathFullyQualified(value) ||
            value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/');

    private static async Task<LegacyGmFrozenIntent> ReadFrozenAsync(string path, FreezeReview freeze, CancellationToken token)
    {
        using var input = File.OpenRead(ReviewedRestoreEvidence.RequireRegularPath(path, directory: false));
        int limit = freeze.Kind == LegacyGmIntentKind.WebRequest ? 8192 : 16384;
        if (input.Length <= 0 || input.Length > limit)
            throw new InvalidDataException("The frozen intent exceeds its supported size.");
        byte[] raw = new byte[(int)input.Length];
        await input.ReadExactlyAsync(raw, token);
        if (input.ReadByte() != -1 ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(raw), Convert.FromHexString(freeze.FrozenJsonSha256)))
            throw new InvalidDataException("The frozen intent differs from the pinned freeze review.");
        var frozen = LegacyGmIntentFacts.ReadFrozenIntent(freeze.Kind, raw);
        if (frozen is null || frozen.Intent.OperationId != freeze.OperationId || frozen.Intent.TemplateId != freeze.TemplateId ||
            (freeze.Kind == LegacyGmIntentKind.WebRequest ? frozen.SourceIdentity != freeze.LegacyWebSourceIdentity :
                frozen.ResourceHash != freeze.TemplateResourceHash))
            throw new InvalidDataException("The frozen intent does not match the reviewed operation, template or source.");
        return frozen;
    }

    private static async Task VerifyPvfAsync(FreezeReview freeze, CancellationToken token)
    {
        using var input = File.OpenRead(ReviewedRestoreEvidence.RequireRegularPath(freeze.SourcePvfPath, directory: false));
        if (input.Length <= 0 ||
            !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(input, token), Convert.FromHexString(freeze.SourcePvfSha256)))
            throw new InvalidDataException("The sealed historical PVF differs from the pinned freeze review.");
    }

    private static (LegacyGmClosedDisposition Disposition, string LedgerRows) ReadExpectedFacts(PreparedBatches batches,
        RestoredRowsVerificationReport approved, LegacyGmFrozenIntent frozen, string templateHash, CancellationToken token)
    {
        if (batches.Modules != approved.Modules || Convert.ToHexString(batches.MigrationId) != approved.MigrationId)
            throw new InvalidDataException("The reproduced origin migration differs from the approved ledger.");
        byte[] normalized = Convert.FromHexString(approved.NormalizedSha256);
        using var hash = new LegacyGmLedgerFingerprint(batches.MigrationId, normalized);
        var roles = new Dictionary<ushort, long>();
        bool targetExists = false, delivery = false, ambiguous = false;
        LocalRewardReceipt? receipt = null;
        long ownerRevision = 0, count = 0;
        var intent = frozen.Intent;
        string key = LegacyGmIntentFacts.ReceiptKey(intent.OperationId);
        foreach (var batch in batches.ReadBatches(token))
        {
            var table = batch.Table;
            hash.Append(batch.Number, batches.MigrationId, normalized, Encoding.ASCII.GetBytes(table.Name), table.Digest(token), table.Rows.Count);
            count++;
            if (table.Name == "local_entry_characters")
            {
                int id = table.ColumnIndex("id"), account = table.ColumnIndex("account"), revision = table.ColumnIndex("revision"),
                    gameplay = table.ColumnIndex("gameplay_json");
                foreach (var row in table.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    ushort owner = checked((ushort)(long)row[id]!);
                    if (!((byte[])row[account]!).AsSpan().SequenceEqual("local"u8) || !roles.TryAdd(owner, (long)row[revision]!))
                        throw new InvalidDataException("The mapped historical role ownership is ambiguous.");
                    targetExists |= owner == intent.Character;
                    if (frozen.CanEstablishAbsence && !delivery && !ambiguous)
                    {
                        try { delivery = LegacyGmIntentFacts.HasReviewedDelivery((byte[])row[gameplay]!, intent.OperationId, token); }
                        catch (Exception error) when (error is JsonException or DecoderFallbackException) { ambiguous = true; }
                    }
                }
            }
            else if (table.Name == "local_character_receipts")
            {
                int id = table.ColumnIndex("character_id"), json = table.ColumnIndex("receipts_json");
                foreach (var row in table.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    ushort owner = checked((ushort)(long)row[id]!);
                    if (!roles.Remove(owner, out long revision))
                        throw new InvalidDataException("The mapped historical receipt has no unique role owner.");
                    var observed = LegacyGmIntentFacts.ReadReceipt((byte[])row[json]!, intent, key, owner,
                        receipt is not null, reviewed: true, token);
                    if (observed.Error is not null)
                        throw new InvalidDataException("The mapped historical GM receipt conflicts with the frozen intent.");
                    if (observed.Receipt is { } match)
                    {
                        receipt = match;
                        ownerRevision = revision;
                    }
                }
            }
        }

        var fingerprints = hash.Finish();
        if (count != approved.Batches || fingerprints.Payloads != approved.LedgerSha256)
            throw new InvalidDataException("The reproduced batches differ from the approved ledger.");
        if (!targetExists || roles.Count != 0)
            throw new InvalidDataException("The frozen intent does not have a complete historical role and receipt snapshot.");
        if (receipt is not null)
        {
            if (LegacyGmIntentFacts.ValidateReceipt(receipt, intent, key, templateHash, ownerRevision, out _) != LegacyGmReconciliationStatus.Ready)
                throw new InvalidDataException("The mapped historical GM receipt is not an exact match.");
            return (LegacyGmClosedDisposition.Ready, fingerprints.Rows);
        }

        if (!frozen.CanEstablishAbsence || delivery || ambiguous)
            throw new InvalidDataException("The exact snapshot cannot establish historical absence for this frozen intent.");
        return (LegacyGmClosedDisposition.Absent, fingerprints.Rows);
    }
}
