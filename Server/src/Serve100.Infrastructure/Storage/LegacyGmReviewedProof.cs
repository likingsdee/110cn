using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Infrastructure.Storage;

internal enum LegacyGmIntentKind { WebRequest = 1, MailOutbox = 2 }
internal enum LegacyGmClosedDisposition { Ready = 1, Absent = 2 }

internal sealed record LegacyGmReviewedBinding(Guid DatabaseId, Guid ServerUuid, uint Port, string Database, string Modules,
    string OriginalSha256, string NormalizedSha256, string SourcePvfSha256, string? LegacyWebSourceIdentity,
    string TemplateResourceHash, string FreezeReviewSha256, string ApprovalSha256, string MigrationId, string LedgerSha256,
    string LedgerRowsSha256, long Batches, LegacyGmClosedDisposition ClosedDisposition);

internal sealed record LegacyGmReviewedProof(int FormatVersion, LegacyGmIntentKind Kind, Guid OperationId,
    LegacyGmReviewedBinding Binding, string FrozenJsonSha256, string AuthenticationTag)
{
    internal static readonly JsonSerializerOptions StrictJson = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal bool HasValidShape() =>
        FormatVersion == 2 && Kind is LegacyGmIntentKind.WebRequest or LegacyGmIntentKind.MailOutbox &&
        OperationId != Guid.Empty && Binding is { } source && source.DatabaseId != Guid.Empty && source.ServerUuid != Guid.Empty &&
        source.Port is >= 1 and <= 65535 && source.Database is { Length: >= 1 and <= 64 } &&
        source.Database.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') &&
        IsLocalEntryManifest(source.Modules) && source.Batches > 0 &&
        source.ClosedDisposition is LegacyGmClosedDisposition.Ready or LegacyGmClosedDisposition.Absent &&
        IsDigest(source.OriginalSha256) && IsDigest(source.NormalizedSha256) && IsDigest(source.SourcePvfSha256) &&
        (Kind == LegacyGmIntentKind.WebRequest ? IsDigest(source.LegacyWebSourceIdentity) : source.LegacyWebSourceIdentity is null) &&
        IsDigest(source.TemplateResourceHash) && IsDigest(source.FreezeReviewSha256) && IsDigest(source.ApprovalSha256) &&
        IsDigest(source.MigrationId) && IsDigest(source.LedgerSha256) && IsDigest(source.LedgerRowsSha256) &&
        IsDigest(FrozenJsonSha256) && IsDigest(AuthenticationTag);

    internal bool Authentic(ReadOnlySpan<byte> frozen, ReadOnlySpan<byte> key) =>
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(AuthenticationTag), HMACSHA256.HashData(key, SignedBytes())) &&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(FrozenJsonSha256), SHA256.HashData(frozen));

    // Offline producers can share the versioned byte layout after verifying
    // freeze and import evidence. No production API signs arbitrary proofs.
    internal byte[] SignedBytes()
    {
        var source = Binding;
        string text = string.Join('\n', "S9A1/LegacyGmReceipt/v2", ((int)Kind).ToString(CultureInfo.InvariantCulture),
            OperationId.ToString("N"), source.DatabaseId.ToString("N"), source.ServerUuid.ToString("N"),
            source.Port.ToString(CultureInfo.InvariantCulture), source.Database, source.Modules,
            source.OriginalSha256, source.NormalizedSha256, source.SourcePvfSha256, source.LegacyWebSourceIdentity ?? "",
            source.TemplateResourceHash, source.FreezeReviewSha256, source.ApprovalSha256, source.MigrationId,
            source.LedgerSha256, source.LedgerRowsSha256, source.Batches.ToString(CultureInfo.InvariantCulture),
            ((int)source.ClosedDisposition).ToString(CultureInfo.InvariantCulture), FrozenJsonSha256);
        return Encoding.ASCII.GetBytes(text);
    }

    internal static bool IsDigest(string? value) => value is { Length: 64 } &&
        value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F') && value.Any(character => character != '0');

    internal static bool IsLocalEntryManifest(string? value) => value is
        "foundation,local-entry" or "foundation,counter,local-entry" or "foundation,counter,adjustment,local-entry";
}

internal sealed class LegacyGmLedgerFingerprint : IDisposable
{
    private readonly IncrementalHash payloads;
    private readonly IncrementalHash rows;

    internal LegacyGmLedgerFingerprint(ReadOnlySpan<byte> migration, ReadOnlySpan<byte> source)
    {
        if (migration.Length != 32 || source.Length != 32)
            throw new ArgumentException("Import ledger identities must be SHA-256 values.");
        payloads = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        rows = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        payloads.AppendData("S9A1-ImportLedger/v1\n"u8);
        payloads.AppendData(migration);
        payloads.AppendData(source);
        rows.AppendData("S9A1/LegacyGmLedgerRows/v2\n"u8);
    }

    internal void Append(long batch, ReadOnlySpan<byte> migration, ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> table, ReadOnlySpan<byte> payload, long count)
    {
        if (batch < 0 || count < 0 || migration.Length != 32 || source.Length != 32 ||
            table.Length is < 1 or > 64 || payload.Length != 32)
            throw new ArgumentException("The import ledger row cannot be framed.");
        payloads.AppendData(payload);
        Span<byte> number = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(number, batch);
        rows.AppendData(number);
        rows.AppendData(migration);
        rows.AppendData(source);
        BinaryPrimitives.WriteInt32LittleEndian(number, table.Length);
        rows.AppendData(number[..sizeof(int)]);
        rows.AppendData(table);
        rows.AppendData(payload);
        BinaryPrimitives.WriteInt64LittleEndian(number, count);
        rows.AppendData(number);
    }

    internal (string Payloads, string Rows) Finish() =>
        (Convert.ToHexString(payloads.GetHashAndReset()), Convert.ToHexString(rows.GetHashAndReset()));

    public void Dispose()
    {
        payloads.Dispose();
        rows.Dispose();
    }
}
