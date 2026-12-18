using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal enum LegacyGmReconciliationStatus { Ready, Absent, Mismatch, Unsupported, Unavailable }

internal sealed record LegacyGmFrozenIntent(LocalGmMailGrantCommand Intent, string? SourceIdentity, string? ResourceHash,
    string? State, string? Result = null)
{
    internal bool CanEstablishAbsence => (State is null or "Queued") && Result is null;
}

// Shared historical facts for the offline signer and the read-only Host verifier.
internal static class LegacyGmIntentFacts
{
    private const string ReceiptVersion = "AuthorizedLocalGmMail/v1";
    private const string ReceiptSource = "LocalOperator";
    private const string WebReason = "S9A1 GM 工作台物品发放";
    private const string MailKeyPrefix = "gm-mail:";
    internal static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions FrozenOptions = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record WebRequest(ushort CharacterId, uint TemplateId, uint Count, Guid RequestId, string SourceIdentity);
    private sealed record OutboxEntry(LocalGmMailGrantCommand Intent, string State, DateTimeOffset Created,
        string ResourceHash, string? Result = null);

    internal static LegacyGmFrozenIntent? ReadFrozenIntent(LegacyGmIntentKind kind, ReadOnlySpan<byte> json)
    {
        _ = StrictUtf8.GetCharCount(json);
        if (kind == LegacyGmIntentKind.WebRequest)
        {
            var web = JsonSerializer.Deserialize<WebRequest>(json, FrozenOptions);
            if (web is null || web.TemplateId <= 2 || !IsHash(web.SourceIdentity))
                return null;
            var intent = new LocalGmMailGrantCommand("local", web.CharacterId, web.TemplateId, web.Count, web.RequestId, WebReason);
            return ValidIntent(intent) ? new(intent, web.SourceIdentity, null, null) : null;
        }

        var entry = JsonSerializer.Deserialize<OutboxEntry>(json, FrozenOptions);
        if (entry?.Intent is not { } queued || entry.State is not ("Queued" or "Delivered" or "Rejected") ||
            entry.Created == default || !IsHash(entry.ResourceHash) || !ValidIntent(queued))
            return null;
        return new(queued, null, entry.ResourceHash, entry.State, entry.Result);
    }

    internal static string ReceiptKey(Guid operationId) => MailKeyPrefix + operationId.ToString("N");

    internal static (LegacyGmReconciliationStatus? Error, LocalRewardReceipt? Receipt) ReadReceipt(byte[] raw,
        LocalGmMailGrantCommand intent, string key, ushort owner, bool priorReceipt, bool reviewed, CancellationToken token)
    {
        _ = StrictUtf8.GetCharCount(raw);
        using var document = JsonDocument.Parse(raw);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return (LegacyGmReconciliationStatus.Unsupported, null);
        LocalRewardReceipt? receipt = null;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            if (!MatchesOperation(property.Name, intent.OperationId))
                continue;
            if (priorReceipt || receipt is not null || owner != intent.Character || property.Name != key)
                return (LegacyGmReconciliationStatus.Mismatch, null);
            receipt = property.Value.Deserialize<LocalRewardReceipt>(reviewed ? LegacyGmReviewedProof.StrictJson : null);
            if (receipt is null)
                return (LegacyGmReconciliationStatus.Unsupported, null);
        }
        return (null, receipt);
    }

    internal static LegacyGmReconciliationStatus ValidateReceipt(LocalRewardReceipt receipt, LocalGmMailGrantCommand intent,
        string key, string templateHash, long ownerRevision, out long mailId)
    {
        mailId = 0;
        if (!SupportsReceiptInput(receipt.Input))
            return LegacyGmReconciliationStatus.Unsupported;
        // Match the exact v1 serializers used by the original GM owner.
        mailId = LocalMailboxRules.StableId($"mail:{intent.Character}:{key}");
        string expectedInput = JsonSerializer.Serialize(new
        {
            Source = ReceiptSource, Version = ReceiptVersion, intent.Account, intent.Character, intent.TemplateId,
            intent.Count, intent.OperationId, intent.Reason, ResourceHash = templateHash
        });
        string expectedResult = JsonSerializer.Serialize(new LocalGmMailAuditResult(mailId, intent.TemplateId, intent.Count, templateHash));
        return receipt.Key != key || receipt.Input != expectedInput || receipt.Result != expectedResult ||
            receipt.Revision <= 0 || receipt.Revision > ownerRevision
            ? LegacyGmReconciliationStatus.Mismatch : LegacyGmReconciliationStatus.Ready;
    }

    internal static bool HasReviewedDelivery(byte[] raw, Guid operationId, CancellationToken token, bool rowMailbox = false)
    {
        _ = StrictUtf8.GetCharCount(raw);
        using var document = JsonDocument.Parse(raw);
        if (ExactProperty(document.RootElement, "Mailbox") is not { } mailbox)
            return false;

        if (ExactProperty(mailbox, "DeliveryReceipts") is { } deliveries)
        {
            if (deliveries.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            foreach (var delivery in deliveries.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                if (MatchesOperation(delivery.Name, operationId))
                    return true;
            }
        }

        if (ExactProperty(mailbox, "Mails") is not { } mails)
            return false;
        bool projected = rowMailbox && mails.ValueKind == JsonValueKind.Object;
        if (!projected && mails.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        IEnumerable<JsonElement> letters = projected
            ? MySqlMailboxReadJson.OrderedMails(mails)
            : mails.EnumerateArray();
        foreach (var mail in letters)
        {
            token.ThrowIfCancellationRequested();
            if (ExactProperty(mail, "DeliveryKey") is not { } key)
                continue;
            if (key.ValueKind != JsonValueKind.String)
                throw new JsonException();
            if (MatchesOperation(key.GetString()!, operationId))
                return true;
        }
        return false;
    }

    private static JsonElement? ExactProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        JsonElement? result = null;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Name != name || result is not null)
                throw new JsonException();
            result = property.Value;
        }
        return result;
    }

    private static bool MatchesOperation(string key, Guid operationId) =>
        key.StartsWith(MailKeyPrefix, StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParse(key.AsSpan(MailKeyPrefix.Length), out Guid operation) && operation == operationId;

    private static bool ValidIntent(LocalGmMailGrantCommand intent) =>
        intent.Account == "local" && intent.Character != 0 && intent.TemplateId is > 0 and < uint.MaxValue &&
        intent.Count is > 0 and <= 1_000_000 && intent.OperationId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(intent.Reason) && intent.Reason.Length <= 256 && !intent.Reason.Any(char.IsControl);

    private static bool SupportsReceiptInput(string? input)
    {
        if (input is null)
            return false;
        using var document = JsonDocument.Parse(input);
        return document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("Version", out var version) &&
            version.ValueKind == JsonValueKind.String && version.GetString() == ReceiptVersion;
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
