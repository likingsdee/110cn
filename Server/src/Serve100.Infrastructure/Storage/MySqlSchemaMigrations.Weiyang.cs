using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeWeiyangInventoriesAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,CancellationToken token)
    {
        foreach(string name in new[]{"local_item_assets","local_asset_position_registry"})
        {
            if(!present.ContainsKey(name))continue;
            var current=MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name==name);
            try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name==name),token);continue;}
            catch(InvalidDataException){/* The guild step owns its later inventory partition constraint. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,
                    MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(t => t.Name == name), token);
                continue;
            }
            catch (InvalidDataException) { /* Extended cargo capacity step owns its expanded slot range. */ }
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,
                    MySqlSchemaDefinition.BeforeExtendedCargo.Single(t => t.Name == name), token);
                continue;
            }
            catch (InvalidDataException) { /* The older guild layouts follow. */ }
            // The cargo CHECK and guild-medal CHECK have independent owners.
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaDefinition.WithExtendedCargo(current), token);
                continue;
            }
            catch (InvalidDataException) { /* Continue with the pre-cargo guild layout. */ }
            try{await MySqlSchemaValidator.ValidateTableAsync(db,current,token);continue;}
            catch(InvalidDataException)
            {await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreWeiyangLocalEntry.Single(t=>t.Name==name),token);}
            // MySQL8.4 atomically applies each ALTER. A restart can encounter
            // either exact old or exact new table, never authorize a partial schema.
            string sql=name=="local_item_assets"?"""
                ALTER TABLE local_item_assets
                DROP CHECK local_item_assets_chk_5,
                DROP CHECK local_item_assets_chk_10,
                MODIFY COLUMN account_slot BIGINT GENERATED ALWAYS AS
                    (CASE WHEN location IN (12,44,45,48) THEN slot ELSE NULL END) VIRTUAL,
                ADD CONSTRAINT local_item_assets_chk_5 CHECK (location IN (0,2,3,7,12,38,44,45,47,48,255)),
                ADD CONSTRAINT local_item_assets_chk_10 CHECK
                    ((location IN (12,44,45,48) AND character_id IS NULL)
                    OR (location NOT IN (12,44,45,48,255) AND character_id IS NOT NULL) OR location=255)
                """:"""
                ALTER TABLE local_asset_position_registry
                DROP CHECK local_asset_position_registry_chk_1,
                DROP CHECK local_asset_position_registry_chk_2,
                ADD CONSTRAINT local_asset_position_registry_chk_1 CHECK (location IN (12,44,45,48)),
                ADD CONSTRAINT local_asset_position_registry_chk_2 CHECK
                    ((location=12 AND slot BETWEEN 0 AND 255) OR (location=44 AND slot BETWEEN 0 AND 23)
                    OR (location=45 AND slot BETWEEN 0 AND 49) OR (location=48 AND slot BETWEEN 0 AND 99))
                """;
            await ExecuteAsync(db,sql,token);
            await MySqlSchemaValidator.ValidateTableAsync(db,current,token);
        }
    }
}
