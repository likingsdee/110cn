namespace Serve100.Game;

/// <summary>Only server-owned carrying admission. Native combat consumes the complete jade projection itself.</summary>
public static class LocalWeiyangAttributeRules
{
    // Native type49 dispatch00BAD42A/BB2EB8 ->00BB210F adds the collected value to inventory limit.
    // 00BBB970 collects the real item in slot200;00BBBAD2/BBBB92 multiply each value by OddData column5.
    public static long InventoryWeightBonus(LocalAssetsSnapshot assets,ILocalWeiyangOddCatalog? catalog)
    {
        long total=0;
        foreach(var row in assets.Items.Where(r=>r.Location==LocalWeiyangAssetRules.OddInventory
            &&r.Slot==LocalWeiyangAssetRules.RealWear&&r.Template.Kind==LocalItemKind.WeiyangOdd))
        {
            LocalWeiyangAssetRules.ValidateState(row);
            foreach(var option in row.Attributes.WeiyangOdd!.EnumerateOptions().Where(o=>o.TypeId==49))
            {
                var definition=catalog?.GetOption("inventory max weight","[real]")
                    ??throw new InvalidDataException("Worn jade carrying bonus requires its prepared OddData definition");
                if(option.MountingId!=0||definition.Key!="inventory max weight"||definition.MountingSlot!="[real]"
                    ||definition.NativeColumns.Length!=7||definition.NativeColumns[4]<=0
                    ||option.Value<definition.NativeColumns[0]||option.Value>definition.NativeColumns[1])
                    throw new InvalidDataException("Worn jade carrying option differs from its complete native definition");
                total=checked(total+checked((long)option.Value*definition.NativeColumns[4]));
            }
        }
        return total;
    }
}
