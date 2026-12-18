using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAdventureExperienceCredit(byte SourceLevel,uint Award)
{
    public static LocalAdventureExperienceCredit? For(LocalAccountSnapshot account,byte sourceLevel,uint award)
        =>account.AdventureEconomy is not null&&award!=0?new(sourceLevel,award):null;
}

public static class LocalAdventureEarnings
{
    // Only freshly generated receipts are eligible. Loading archived receipts does not award past experience again.
    public static LocalAdventureState Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        var state=account.Adventure;
        if(account.AdventureEconomy is not {} resources||ReferenceEquals(before.Receipts,next.Receipts)
            ||next.Receipts.Count<=before.Receipts.Count)return state;
        foreach(var row in LocalReceiptChanges.NewReceipts(before,next))
        {
            bool source=row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                ||row.Key.StartsWith("dungeon-settlement:v1:",StringComparison.Ordinal)&&row.Key.EndsWith(":result",StringComparison.Ordinal)
                ||row.Key.StartsWith("quest:",StringComparison.Ordinal)||row.Key.StartsWith("quest-daily:",StringComparison.Ordinal);
            if(!source||!row.Result.Contains("\"AdventureCredit\":",StringComparison.Ordinal))continue;
            using var json=JsonDocument.Parse(row.Result);
            if(!json.RootElement.TryGetProperty("AdventureCredit",out var field))continue;
            var credit=field.Deserialize<LocalAdventureExperienceCredit>()??throw new InvalidDataException("Missing adventure experience credit");
            byte maxLevel=Math.Max(LocalProgressionRules.MaximumLevel,resources.CharacterMaxLevel);
            if(credit.SourceLevel==0||credit.SourceLevel>maxLevel||credit.Award==0)
                throw new InvalidDataException("Invalid adventure experience credit");
            state=resources.Earn(state,credit.SourceLevel,credit.Award);
        }
        return state;
    }
}
