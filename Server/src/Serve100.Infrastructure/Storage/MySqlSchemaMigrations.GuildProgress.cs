using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeGuildProgressAsync(MySqlConnection db,bool preparing,CancellationToken token)
    {
        var current=MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name=="local_entry_accounts");bool marked;
        try{await MySqlSchemaValidator.ValidateTableAsync(db,current,token);marked=true;}
        catch(InvalidDataException)
        {await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name==current.Name),token);marked=false;}
        var present=await MySqlSchemaValidator.ReadTablesAsync(db,token);
        if(present.ContainsKey("local_item_assets"))
        {
            var inventory = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == "local_item_assets");
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, inventory, token);
            }
            catch (InvalidDataException)
            {
                try
                {
                    await MySqlSchemaValidator.ValidateTableAsync(db,
                        MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(t => t.Name == inventory.Name), token);
                }
                catch (InvalidDataException)
                {
                    var previous = MySqlSchemaDefinition.BeforeExtendedCargo.Single(t => t.Name == inventory.Name);
                    try
                    {
                        await MySqlSchemaValidator.ValidateTableAsync(db, previous, token);
                    }
                    catch (InvalidDataException)
                    {
                        if (marked && !preparing)
                            throw new InvalidDataException("Marked guild progress schema has an older or changed guardian-gem inventory constraint");
                        var legacyMedals = MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t => t.Name == inventory.Name);
                        var upgraded = inventory;
                        try
                        {
                            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaDefinition.WithExtendedCargo(legacyMedals), token);
                        }
                        catch (InvalidDataException)
                        {
                            await MySqlSchemaValidator.ValidateTableAsync(db, legacyMedals, token);
                            upgraded = previous;
                        }
                        await ExecuteAsync(db, "ALTER TABLE local_item_assets DROP CHECK local_item_assets_chk_15, ADD CONSTRAINT local_item_assets_chk_15 CHECK (" + MySqlSchemaDefinition.GuildGuardianGemCheck + ")", token);
                        await MySqlSchemaValidator.ValidateTableAsync(db, upgraded, token);
                    }
                }
            }
            if(!marked)
            {
                using var gems=db.CreateCommand();gems.CommandText="SELECT COUNT(*) FROM local_item_assets WHERE JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.GuardianGem')=CAST('true' AS JSON)";
                if(Convert.ToInt64(await gems.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Unmarked guild progress prefix contains unreviewed guardian gems");
            }
        }
        var services=MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name=="local_guild_services");
        try{await MySqlSchemaValidator.ValidateTableAsync(db,services,token);}
        catch(InvalidDataException)
        {
            if(marked&&!preparing)throw new InvalidDataException("Marked guild progress schema has an older or changed member memo budget");
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name==services.Name),token);
            await ExecuteAsync(db,"ALTER TABLE local_guild_services DROP CHECK local_guild_services_chk_2, ADD CONSTRAINT local_guild_services_chk_2 CHECK ((length(memos_json) <= 131072))",token);
            await MySqlSchemaValidator.ValidateTableAsync(db,services,token);
        }
        present=await MySqlSchemaValidator.ReadTablesAsync(db,token);
        foreach(var table in MySqlSchemaDefinition.GuildProgressTables)
        {
            if(!present.ContainsKey(table.Name))
            {
                if(marked&&!preparing)throw new InvalidDataException("Marked guild progress schema has a missing business table");
                await ExecuteAsync(db,table.CreateSql,token);
            }
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
        if(!marked)
        {
            using var count=db.CreateCommand();count.CommandText="SELECT (SELECT COUNT(*) FROM local_guild_progress)+(SELECT COUNT(*) FROM local_guild_progress_receipts)";
            if(Convert.ToInt64(await count.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Unmarked guild progress prefix contains unreviewed business rows");
            await ExecuteAsync(db,"ALTER TABLE local_entry_accounts ADD COLUMN guild_progress_format tinyint NOT NULL DEFAULT '1' AFTER guild_services_format, ADD CONSTRAINT local_entry_accounts_chk_26 CHECK ((guild_progress_format = 1))",token);
            await MySqlSchemaValidator.ValidateTableAsync(db,current,token);
        }
    }
}
