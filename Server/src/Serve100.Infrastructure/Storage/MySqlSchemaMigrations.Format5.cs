using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeFormat5Async(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] definitions,
        MySqlStoragePhase phase,bool maintenance,CancellationToken token)
    {
        var additions=MySqlSchemaDefinition.Format5Tables;
        using var version=db.CreateCommand();
        version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(phase==MySqlStoragePhase.Active&&marked<5&&!maintenance)
            throw new InvalidDataException("Format 5 requires stopped database maintenance");
        foreach(var table in additions)
        {
            if(!present.ContainsKey(table.Name))
            {
                if(phase!=MySqlStoragePhase.Preparing&&marked>=5)
                    throw new InvalidDataException("Marked table is missing: "+table.Name);
                continue;
            }
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
            if(marked>=5)continue;
            using var count=db.CreateCommand();
            count.CommandText=$"SELECT COUNT(*) FROM `{table.Name}`";
            if(Convert.ToInt64(await count.ExecuteScalarAsync(token))!=0)
                throw new InvalidDataException("Unmarked table already contains player data: "+table.Name);
        }
        if(phase==MySqlStoragePhase.Preparing||additions.All(table=>present.ContainsKey(table.Name)))return;
        foreach(var prior in definitions.Except(additions))
            await MySqlSchemaValidator.ValidateTableAsync(db,prior,token);
        foreach(var table in additions.Where(table=>!present.ContainsKey(table.Name)))
        {
            await ExecuteAsync(db,table.CreateSql,token);
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
    }
}
