using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeInventoryAuditAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] prior,
        MySqlStoragePhase phase,bool maintenance,CancellationToken token)
    {
        using var version=new MySqlCommand("SELECT format_version FROM s9a1_storage_state WHERE singleton=1",db);
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(marked<9&&phase==MySqlStoragePhase.Active&&!maintenance)
            throw new InvalidDataException("Inventory audit format 9 requires explicit stopped database maintenance");

        var table=MySqlSchemaDefinition.InventoryAudit;
        if(!present.ContainsKey(table.Name))
        {
            if(phase==MySqlStoragePhase.Preparing)return;
            if(marked>=9)throw new InvalidDataException("The recorded inventory audit table is missing");
            foreach(var definition in prior)await MySqlSchemaValidator.ValidateTableAsync(db,definition,token);
            await ExecuteAsync(db,table.CreateSql,token);
        }
        await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        if(marked<9)
        {
            using var rows=new MySqlCommand("SELECT EXISTS(SELECT 1 FROM local_inventory_audit)",db);
            if(Convert.ToInt32(await rows.ExecuteScalarAsync(token))!=0)
                throw new InvalidDataException("An unfinished inventory audit upgrade cannot contain saved data");
        }
    }
}
