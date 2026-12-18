namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> BeforeExtendedCargo => RentalLocalEntry.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> ExtendedCargoLocalEntry = new(() =>
        BeforeExtendedCargo.Select(WithExtendedCargo).ToArray());

    // Preserve the exact published format-11 definitions for stopped upgrades.
    private const string PreviousItemLocations = "(`location` in (0,2,3,7,12,38,44,45,47,48,255))";
    private const string PreviousWeaponLocations = "(`location` in (0,2,3,12,255))";
    private const string TemporaryWeaponSlot = "((`location` = 255) and (`slot` between 0 and 65535))";
    private const string ExtendedCargoSlot = "((`location` = 49) and (`slot` between 0 and 7))";
    internal const string ExtendedCargoItemLocationCheck = "(" + PreviousItemLocations + " or " + ExtendedCargoSlot + ")";
    internal const string ExtendedCargoWeaponLocationCheck = "(`location` in (0,2,3,12,49,255))";
    internal const string ExtendedCargoWeaponSlotTail = ExtendedCargoSlot + " or " + TemporaryWeaponSlot;

    internal static MySqlTableDefinition WithExtendedCargo(MySqlTableDefinition table) => table.Name switch
    {
        "local_item_assets" => table with { CreateSql = table.CreateSql.Replace(
            PreviousItemLocations, ExtendedCargoItemLocationCheck, StringComparison.Ordinal) },
        "local_weapon_assets" => table with { CreateSql = table.CreateSql
            .Replace(PreviousWeaponLocations, ExtendedCargoWeaponLocationCheck, StringComparison.Ordinal)
            .Replace(TemporaryWeaponSlot, ExtendedCargoWeaponSlotTail, StringComparison.Ordinal)
            // MySQL resolves regexp_like constants to the ASCII input on ALTER.
            .Replace("_utf8mb4'^[0-9A-Fa-f]{32}$'", "_ascii'^[0-9A-Fa-f]{32}$'", StringComparison.Ordinal)
            .Replace("_utf8mb4'^[0-9A-Fa-f]{64}$'", "_ascii'^[0-9A-Fa-f]{64}$'", StringComparison.Ordinal) },
        _ => table
    };
}
