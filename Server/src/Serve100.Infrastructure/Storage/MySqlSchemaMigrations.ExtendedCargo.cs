using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeExtendedCargoAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, CancellationToken token)
    {
        foreach (string name in new[] { "local_item_assets", "local_weapon_assets" })
        {
            if (!present.ContainsKey(name))
                continue;
            var current = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == name);
            var upgraded = MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(t => t.Name == name);
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
                continue;
            }
            catch (InvalidDataException)
            {
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db, upgraded, token);
                    continue;
                }
                catch (InvalidDataException)
                {
                    var previous = MySqlSchemaDefinition.BeforeExtendedCargo.Single(t => t.Name == name);
                    await MySqlSchemaValidator.ValidateTableAsync(db, previous, token);
                }
            }

            // Each table's CHECK changes are atomic. A resumed upgrade can
            // only proceed from the exact old or new definition for each table.
            string alter = name == "local_item_assets" ? $"""
                ALTER TABLE local_item_assets DROP CHECK local_item_assets_chk_5,
                    ADD CONSTRAINT local_item_assets_chk_5 CHECK ({MySqlSchemaDefinition.ExtendedCargoItemLocationCheck})
                """ : $"""
                ALTER TABLE local_weapon_assets DROP CHECK local_weapon_assets_chk_9,
                    DROP CHECK local_weapon_assets_chk_16,
                    ADD CONSTRAINT local_weapon_assets_chk_9 CHECK ({MySqlSchemaDefinition.ExtendedCargoWeaponLocationCheck}),
                    ADD CONSTRAINT local_weapon_assets_chk_16 CHECK (
                        (((`location` = 0) and (`slot` between 3 and 64)) or ((`location` = 3) and (`slot` in (12,24))) or
                        ((`location` = 2) and (`slot` between 0 and 263)) or ((`location` = 12) and (`slot` between 0 and 255)) or
                        {MySqlSchemaDefinition.ExtendedCargoWeaponSlotTail}))
                """;
            await ExecuteAsync(db, alter, token);
            await MySqlSchemaValidator.ValidateTableAsync(db, upgraded, token);
        }
    }
}
