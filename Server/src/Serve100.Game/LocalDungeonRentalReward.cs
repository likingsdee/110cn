using System.Text.Json;

namespace Serve100.Game;

public static class LocalDungeonRentalRewardRules
{
    public static uint Award(LocalAssetsSnapshot before,LocalDungeonState run,ILocalWeaponRentalCatalog catalog)
    {
        if(catalog.MaximumPoints is 0 or >400||catalog.DungeonClearPoints>catalog.MaximumPoints||before.RentalPoints>catalog.MaximumPoints)
            throw new InvalidDataException("Invalid rental clear policy or balance");
        if(run.Definition is not {UsesOrdinaryRewards:true,DisableClearReward:false} definition
            ||!run.DungeonCleared||catalog.ExcludedDungeons.Contains(definition.Id))return 0;
        return Math.Min(catalog.DungeonClearPoints,catalog.MaximumPoints-before.RentalPoints);
    }

    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        LocalDungeonState run,ILocalWeaponRentalCatalog catalog)
    {
        uint award=Award(before,run,catalog);string key=LocalDungeonSettlementRules.ResultKey(run);
        if(award==0||before.Receipts.ContainsKey(key)||!next.Receipts.TryGetValue(key,out var receipt)
            ||next.RentalPoints!=before.RentalPoints+award)
            throw new InvalidDataException("Rental clear reward lacks a new settlement or exact balance");
        var entry=LocalDungeonSettlementRules.ReadEntry(account,before,run);
        var input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input)
            ??throw new InvalidDataException("Missing rental settlement input");
        var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result)
            ??throw new InvalidDataException("Missing rental settlement result");
        byte[] body=Convert.FromBase64String(input.Body);
        if(body.Length<42||body.Length>46+7*byte.MaxValue||((body.Length-42)%7!=0&&(body.Length-46)%7!=0)
            ||receipt.Input!=JsonSerializer.Serialize(entry with {Body=input.Body})
            ||result.RentalPointsAward!=award||result.RankPoint!=body[10]
            ||result.ElapsedMilliseconds!=entry.ElapsedMilliseconds||result.MonsterExperienceTotals.IsDefault
            ||!result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals))
            throw new InvalidDataException("Rental clear reward differs from its committed clear proof");
    }
}
