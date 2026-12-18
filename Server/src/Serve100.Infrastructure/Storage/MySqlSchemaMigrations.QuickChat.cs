using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeQuickChatAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] definitions,
        MySqlStoragePhase phase,bool activeCloudOnly,CancellationToken token)
    {
        var table=MySqlSchemaDefinition.QuickChat;
        using var version=db.CreateCommand();
        version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(marked<4&&phase==MySqlStoragePhase.Active&&!activeCloudOnly)
            throw new InvalidDataException("Quick chat schema upgrade requires explicit stopped-cloud maintenance.");
        if(present.ContainsKey(table.Name))
        {
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
            if(marked<4)
            {
                using var count=db.CreateCommand();count.CommandText="SELECT COUNT(*) FROM local_account_quick_chat";
                if(Convert.ToInt64(await count.ExecuteScalarAsync(token))!=0)
                    throw new InvalidDataException("An unfinished quick chat upgrade cannot contain unowned saved data.");
            }
            return;
        }
        if(phase==MySqlStoragePhase.Preparing)return;
        if(marked>=4)throw new InvalidDataException("The marked quick chat table is missing; restore the saved account blocks.");
        // No new DDL until every historical table is exactly recognized.
        foreach(var prior in definitions.Where(candidate=>candidate!=table))
            await MySqlSchemaValidator.ValidateTableAsync(db,prior,token);
        await ExecuteAsync(db,table.CreateSql,token);
        await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
    }
}
