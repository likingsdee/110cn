using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomWarAdmissionResetReceipt(string Policy,Guid OperationId,ushort CharacterId,
    long SourceRevision,DateTimeOffset At,long Day,long Week,byte DailyUsed,byte WeeklyUsed,
    byte DailyCredit,byte WeeklyCredit,string Reason);

public static partial class LocalEvildomWarAdmissionRules
{
    private const string ResetPrefix=Prefix+"reset:",ResetPolicy="evildom-admission-reset:v1",ResetResult="allowance-reset";

    // Offline planning only. The maintenance caller fences the actual owner,
    // backs up the target, and appends this receipt and the character revision
    // in one transaction. No player command or implicit reset invokes this.
    public static LocalRewardReceipt PlanReset(LocalAssetsSnapshot assets,Guid operation,DateTimeOffset now,string reason)
    {
        if(operation==Guid.Empty||assets.CharacterId==0||assets.Revision<0||!ResetReason(reason))
            throw new InvalidDataException("Evildom reset identity or reason is invalid");
        string key=ResetPrefix+operation.ToString("N");
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom reset operation already exists; inspect its committed receipt");
        var counts=Read(assets,now);
        if(counts.DailyRemaining!=0&&counts.WeeklyRemaining!=0)
            throw new InvalidDataException("Evildom entry allowance is already available");
        byte daily=counts.DailyRemaining==0?(byte)1:(byte)0,weekly=counts.WeeklyRemaining==0?(byte)1:(byte)0;
        _=checked((byte)(counts.DailyUsed+counts.DailyRemaining+daily));
        _=checked((byte)(counts.WeeklyUsed+counts.WeeklyRemaining+weekly));
        var reset=new LocalEvildomWarAdmissionResetReceipt(ResetPolicy,operation,assets.CharacterId,assets.Revision,
            now.ToUniversalTime(),counts.Day,counts.Week,counts.DailyUsed,counts.WeeklyUsed,daily,weekly,reason);
        return new(key,JsonSerializer.Serialize(reset),ResetResult,checked(assets.Revision+1));
    }

    private static bool ResetReason(string? reason)=>reason is {Length:>0 and <=160}
        &&reason==reason.Trim()&&!reason.Any(char.IsControl);

    private static void ReadReset(LocalAssetsSnapshot assets,Ledger ledger,KeyValuePair<string,LocalRewardReceipt> pair,long revision)
    {
        var saved=pair.Value;LocalEvildomWarAdmissionResetReceipt reset;
        try{reset=JsonSerializer.Deserialize<LocalEvildomWarAdmissionResetReceipt>(saved.Input)
            ??throw new InvalidDataException("Evildom reset receipt is absent");}
        catch(JsonException error){throw new InvalidDataException("Evildom reset receipt is malformed",error);}
        var before=ledger.Counts(reset.At);
        if(saved.Key!=pair.Key||saved.Revision<=revision||saved.Revision>assets.Revision
            ||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty||saved.Result!=ResetResult
            ||reset.Policy!=ResetPolicy||reset.OperationId==Guid.Empty||reset.CharacterId!=assets.CharacterId
            ||reset.SourceRevision<0||reset.SourceRevision>=long.MaxValue||saved.Revision!=reset.SourceRevision+1
            ||reset.At.Offset!=TimeSpan.Zero||!ResetReason(reset.Reason)
            ||reset.Day!=before.Day||reset.Week!=before.Week||reset.DailyUsed!=before.DailyUsed||reset.WeeklyUsed!=before.WeeklyUsed
            ||reset.DailyCredit!=(before.DailyRemaining==0?1:0)||reset.WeeklyCredit!=(before.WeeklyRemaining==0?1:0)
            ||reset.DailyCredit+reset.WeeklyCredit==0||pair.Key!=ResetPrefix+reset.OperationId.ToString("N")
            ||JsonSerializer.Serialize(reset)!=saved.Input)
            throw new InvalidDataException("Evildom reset conflicts with its target, period or restored allowance");
        _=checked((byte)(before.DailyUsed+before.DailyRemaining+reset.DailyCredit));
        _=checked((byte)(before.WeeklyUsed+before.WeeklyRemaining+reset.WeeklyCredit));
        ledger.DayCredits[reset.Day]=checked((byte)(ledger.DayCredits.GetValueOrDefault(reset.Day)+reset.DailyCredit));
        ledger.WeekCredits[reset.Week]=checked((byte)(ledger.WeekCredits.GetValueOrDefault(reset.Week)+reset.WeeklyCredit));
        ledger.LatestDay=reset.Day;ledger.LatestWeek=reset.Week;
    }
}
