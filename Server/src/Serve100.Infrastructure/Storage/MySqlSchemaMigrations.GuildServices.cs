using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeGuildServicesAsync(MySqlConnection db,bool preparing,CancellationToken token)
    {
        var current=MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name=="local_entry_accounts");bool marked;
        try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name==current.Name),token);marked=true;}
        catch(InvalidDataException)
        {
            try{await MySqlSchemaValidator.ValidateTableAsync(db,current,token);marked=true;}
            catch(InvalidDataException)
            {await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildServicesLocalEntry.Single(t=>t.Name==current.Name),token);marked=false;}
        }
        var present=await MySqlSchemaValidator.ReadTablesAsync(db,token);
        foreach(var table in MySqlSchemaDefinition.GuildServicesTables)
        {
            if(!present.ContainsKey(table.Name))
            {
                if(marked&&!preparing)throw new InvalidDataException("Marked guild services schema has a missing business table");
                await ExecuteAsync(db,table.CreateSql,token);
            }
            try{await MySqlSchemaValidator.ValidateTableAsync(db,table,token);}
            catch(InvalidDataException)
            {await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name==table.Name),token);}
        }
        if(!marked)
        {
            using var count=db.CreateCommand();count.CommandText="SELECT COUNT(*) FROM local_guild_services";
            if(Convert.ToInt64(await count.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Unmarked guild services prefix contains unreviewed business rows");
            await ExecuteAsync(db,"ALTER TABLE local_entry_accounts ADD COLUMN guild_services_format tinyint NOT NULL DEFAULT '1' AFTER guild_cargo_format, ADD CONSTRAINT local_entry_accounts_chk_25 CHECK ((guild_services_format = 1))",token);
            await MySqlSchemaValidator.ValidateTableAsync(db,current,token);
        }
        await UpgradeGuildProgressAsync(db,preparing,token);
    }
}
