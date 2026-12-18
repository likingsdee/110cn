using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private LocalGmOperatorReply? OfflineReply(LocalGmOfflineGrantResult result, string account, ushort character,
        Guid operation, LocalGmWalletGrantCommand? wallet = null, LocalGmMailGrantCommand? mail = null,
        LocalItemTemplate? template = null, string? mailResourceHash = null, bool specialDirect = false)
    {
        if (result.Status == LocalGmOfflineGrantStatus.Busy) return null;
        if (result.Status == LocalGmOfflineGrantStatus.Rejected) return new("Rejected", operation, result.Reason);
        LocalGmOperatorReply Unknown(string? reason = null) => new("Unconfirmed", operation,
            reason ?? "Offline delivery has no confirmed cold receipt; retry the original operation");
        if (result.Status is not (LocalGmOfflineGrantStatus.Granted or LocalGmOfflineGrantStatus.Replay)
            || !result.ReadBack || result.Account is not { } actual || actual.Account != account
            || actual.Selected?.Id != character || result.Assets is not { } assets || assets.CharacterId != character)
            return Unknown(result.Reason);
        string key = wallet is not null ? $"gm-wallet:{operation:N}" : $"gm-mail:{operation:N}";
        if (!assets.Receipts.TryGetValue(key, out var receipt) || receipt.Key != key) return Unknown();
        try
        {
            LocalGmWalletAuditResult? credit = null;
            LocalGmMailAuditResult? delivery = null;
            if (wallet is not null)
            {
                credit = JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result);
                if (credit is null || checked(credit.CeraAfter - credit.CeraBefore) != wallet.CeraAmount
                    || checked(credit.GoldAfter - credit.GoldBefore) != wallet.GoldAmount) return Unknown();
            }
            else
            {
                delivery = JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result);
                string expectedHash = mailResourceHash ?? template?.ResourceHash ?? LocalGmOfflineGrantRules.GoldOnlyResourceHash;
                if (delivery is null || mail is null || (!specialDirect && !mail.IsGoldOnly && template is null)
                    || (specialDirect ? delivery.MailId != 0 : delivery.MailId <= 0)
                    || delivery.TemplateId != mail.TemplateId || delivery.Count != mail.Count
                    || delivery.Gold != mail.Gold
                    || delivery.ResourceHash != expectedHash) return Unknown();
            }
            return new(result.Status.ToString(), operation, CurrentCera: assets.Cera, CharacterRevision: assets.Revision,
                AccountRevision: assets.AccountRevision, ReadBack: true, CurrentGold: assets.Gold,
                WalletGrant: credit, MailGrant: delivery);
        }
        catch (Exception error) when (error is JsonException or OverflowException)
        { return Unknown(error.Message); }
    }

    // A busy first page must not indefinitely block later offline accounts.
    private static T[] PendingWindow<T>(IEnumerable<T> pending, Func<T, Guid> identity, Guid? after)
    {
        var ordered = pending.OrderBy(identity).ToArray();
        return ordered.Where(entry => after is null || identity(entry).CompareTo(after.Value) > 0)
            .Concat(ordered.Where(entry => after is not null && identity(entry).CompareTo(after.Value) <= 0))
            .Take(16).ToArray();
    }
}
