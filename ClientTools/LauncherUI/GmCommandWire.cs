using System.Globalization;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal static class GmCommandWire
{
    internal sealed record MailGrant(long MailId, uint TemplateId, uint Count);
    internal sealed record Reply(string Status, Guid OperationId, string? Reason, bool ReadBack, MailGrant? MailGrant);
    public static Reply ParseReply(string json) => JsonSerializer.Deserialize<Reply>(json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("GM 返回结果为空");
    public static bool Confirmed(Reply reply, Guid operation, uint template, uint count) =>
        reply.Status is "Granted" or "Replay" && reply.OperationId == operation && reply.ReadBack
        && (template == 0 || reply.MailGrant is { MailId: > 0 } mail && mail.TemplateId == template && mail.Count == count);
    public static bool TryInteger(JsonElement element, string name, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var item)) return false;
        return item.ValueKind == JsonValueKind.Number ? item.TryGetInt64(out value)
            : item.ValueKind == JsonValueKind.String && long.TryParse(item.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
