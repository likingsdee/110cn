namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> BeforeExtendedCargoCapacity => BlackDiamondLocalEntry.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> ExtendedCargoCapacityLocalEntry = new(() =>
        BeforeExtendedCargoCapacity.Select(WithExtendedCargoCapacity).ToArray());

    private const string ExtendedCargoSlotExpanded = "((`location` = 49) and (`slot` between 0 and 263))";
    internal const string ExtendedCargoExpandedItemLocationCheck = "(" + PreviousItemLocations + " or " + ExtendedCargoSlotExpanded + ")";
    internal const string ExtendedCargoExpandedWeaponSlotTail = ExtendedCargoSlotExpanded + " or " + TemporaryWeaponSlot;

    internal static MySqlTableDefinition WithExtendedCargoCapacity(MySqlTableDefinition table) => table.Name switch
    {
        "local_entry_characters" => table with
        {
            CreateSql = table.CreateSql
                .Replace(
                    "`personal_capacity_100` bigint NOT NULL DEFAULT '152',",
                    "`personal_capacity_100` bigint NOT NULL DEFAULT '152',\n              `extended_cargo_capacity` bigint NOT NULL DEFAULT '8',",
                    StringComparison.Ordinal)
                .Replace(
                    "CONSTRAINT `local_entry_characters_chk_27` CHECK ((`personal_capacity_100` between 0 and 264)),",
                    "CONSTRAINT `local_entry_characters_chk_27` CHECK ((`personal_capacity_100` between 0 and 264)),\n              CONSTRAINT `local_entry_characters_chk_28` CHECK ((`extended_cargo_capacity` between 8 and 264)),",
                    StringComparison.Ordinal)
        },
        "local_item_assets" => table with
        {
            CreateSql = table.CreateSql.Replace(
                ExtendedCargoItemLocationCheck,
                ExtendedCargoExpandedItemLocationCheck,
                StringComparison.Ordinal)
        },
        "local_weapon_assets" => table with
        {
            CreateSql = table.CreateSql.Replace(
                ExtendedCargoWeaponSlotTail,
                ExtendedCargoExpandedWeaponSlotTail,
                StringComparison.Ordinal)
        },
        _ => table
    };
}
