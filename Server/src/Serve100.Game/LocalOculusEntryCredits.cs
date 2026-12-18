using System.Text.Json;

namespace Serve100.Game;

// Only an audited offline database maintenance operation can append this fact.
// No network request or GM command grants an entry allowance.
public sealed record LocalOculusEntryCreditReceipt(string Policy,Guid OperationId,ushort CharacterId,
    Guid RunId,long EntryRevision,string EntryInput,DateTimeOffset CreditedAt,long Day,long Week,
    bool ReleaseDaily,bool ReleaseWeekly,string Reason);

public static partial class LocalOculusEntryRules
{
    public const string CreditPolicy="OfflineOculusEntryAllowance/v1";
    public const string CreditResult="entry-allowance-restored";
    private const string CreditPrefix="oculus-entry:credit:";
    public static string CreditKey(Guid operation)=>CreditPrefix+operation.ToString("N");

    private static void ApplyCredit(Ledger ledger,LocalAssetsSnapshot assets,LocalRewardReceipt receipt)
    {
        var credit=Parse<LocalOculusEntryCreditReceipt>(receipt.Input);
        var observed=Periods(credit.CreditedAt);
        if(credit.Policy!=CreditPolicy||credit.OperationId==Guid.Empty||receipt.Key!=CreditKey(credit.OperationId)
            ||receipt.Result!=CreditResult||credit.CharacterId!=assets.CharacterId
            ||!ledger.Sources.TryGetValue(credit.RunId,out var source)
            ||credit.EntryRevision!=source.Receipt.Revision||credit.EntryRevision>=receipt.Revision
            ||source.Entry.Policy==UnlimitedPolicy||credit.EntryInput!=source.Receipt.Input||credit.CreditedAt.Offset!=TimeSpan.Zero
            ||credit.CreditedAt<source.Entry.EnteredAt||credit.Day!=Math.Max(ledger.LatestDay,observed.Day)
            ||credit.Week!=Math.Max(ledger.LatestWeek,observed.Week)
            ||!credit.ReleaseDaily&&!credit.ReleaseWeekly||string.IsNullOrWhiteSpace(credit.Reason)
            ||credit.Reason.Length>200||credit.Reason.Any(char.IsControl)
            ||ledger.Ends.TryGetValue(credit.RunId,out var end)&&end.Reason==LocalOculusEntryEndReason.Timeout
            ||JsonSerializer.Serialize(credit)!=receipt.Input)
            throw new InvalidDataException("Oculus offline allowance credit differs from its complete original admission");
        if(credit.ReleaseDaily&&(source.Entry.Day!=credit.Day||ledger.DailyCredits.Contains(credit.RunId)
            ||ledger.Days.GetValueOrDefault(credit.Day)==0)
            ||credit.ReleaseWeekly&&(source.Entry.Week!=credit.Week||ledger.WeeklyCredits.Contains(credit.RunId)
            ||ledger.Weeks.GetValueOrDefault(credit.Week)==0))
            throw new InvalidDataException("Oculus offline allowance credit is duplicated, expired or has no used allowance");
        if(credit.ReleaseDaily){ledger.DailyCredits.Add(credit.RunId);ledger.Days[credit.Day]--;}
        if(credit.ReleaseWeekly){ledger.WeeklyCredits.Add(credit.RunId);ledger.Weeks[credit.Week]--;}
        ledger.LatestDay=credit.Day;ledger.LatestWeek=credit.Week;
    }
}
