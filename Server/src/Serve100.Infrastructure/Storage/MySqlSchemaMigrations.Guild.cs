using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeGuildAsync(MySqlConnection db,IReadOnlyDictionary<string,(string Type,string? Engine)> present,
        bool preparing,CancellationToken token)
    {
        if(!present.ContainsKey("local_entry_accounts"))return;
        var accounts=MySqlSchemaDefinition.PreGuildCargoLocalEntry.Single(t=>t.Name=="local_entry_accounts");
        bool marked;
        try
        {
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name==accounts.Name),token);
            // A fresh committed CREATE prefix can contain only the current
            // account table. Let the common ordered CREATE loop install its
            // character/FK parents before any guild tables; no legacy ALTER
            // is needed when this account marker is already current.
            if(preparing)return;
            marked=true;
        }
        catch(InvalidDataException)
        {
            try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name==accounts.Name),token);marked=true;}
            catch(InvalidDataException)
            {
                try{await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildServicesLocalEntry.Single(t=>t.Name==accounts.Name),token);marked=true;}
                catch(InvalidDataException)
                {
                    try{await MySqlSchemaValidator.ValidateTableAsync(db,accounts,token);marked=true;}
                    catch(InvalidDataException)
                    {await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildLocalEntry.Single(t=>t.Name==accounts.Name),token);marked=false;}
                }
            }
        }
        if(marked&&!preparing)
        {
            foreach(var table in MySqlSchemaDefinition.GuildTables)await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
            await RequireGuildSequenceAsync(db,false,token);await UpgradeGuildCargoAsync(db,preparing,token);return;
        }
        foreach(var table in MySqlSchemaDefinition.GuildTables)
        {
            if(!present.ContainsKey(table.Name))await ExecuteAsync(db,table.CreateSql,token);
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
        if(!marked)
        {
            // No guild writer can have started before the final account marker.
            // A resumable CREATE prefix is valid only while all business tables
            // are empty; never discard or reinterpret an imported guild row.
            using var check=db.CreateCommand();check.CommandText="SELECT (SELECT COUNT(*) FROM local_guilds)+(SELECT COUNT(*) FROM local_guild_members)";
            if(Convert.ToInt64(await check.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Unmarked guild tables contain unreviewed business rows");
            await RequireGuildSequenceAsync(db,true,token);
            await ExecuteAsync(db,"ALTER TABLE local_entry_accounts ADD COLUMN guild_format tinyint NOT NULL DEFAULT '1' AFTER hotkeys, ADD CONSTRAINT local_entry_accounts_chk_23 CHECK ((guild_format = 1))",token);
            await MySqlSchemaValidator.ValidateTableAsync(db,accounts,token);
        }
        await UpgradeGuildCargoAsync(db,preparing,token);
    }
    private static async Task RequireGuildSequenceAsync(MySqlConnection db,bool create,CancellationToken token)
    {
        if(create)await ExecuteAsync(db,"INSERT IGNORE INTO local_guild_state(singleton,high_water) VALUES(1,0)",token);
        using var check=db.CreateCommand();check.CommandText="SELECT COUNT(*)=1 AND MIN(singleton)=1 AND MIN(high_water)>=(SELECT COALESCE(MAX(id),0) FROM local_guilds) FROM local_guild_state";
        if(Convert.ToInt64(await check.ExecuteScalarAsync(token))!=1)throw new InvalidDataException("Guild durable sequence is absent or behind persisted guilds");
    }
}
