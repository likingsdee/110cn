using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    // Prepare owns the same instance-wide advisory lock as the writer before reaching this step.
    private static async Task UpgradeMailboxRowsAsync(MySqlConnection db,IReadOnlyDictionary<string,(string Type,string? Engine)> present,
        MySqlTableDefinition[] prior,MySqlStoragePhase phase,bool activeMaintenance,CancellationToken token)
    {
        var table=MySqlSchemaDefinition.MailboxRows;
        using var query=db.CreateCommand();
        query.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int version=Convert.ToInt32(await query.ExecuteScalarAsync(token));
        if(phase==MySqlStoragePhase.Active && version<7 && !activeMaintenance)
            throw new InvalidDataException("Mailbox format 7 requires explicit stopped database maintenance");
        if(!present.ContainsKey(table.Name))
        {
            if(phase==MySqlStoragePhase.Preparing)return;
            if(version>=7)throw new InvalidDataException("The recorded mailbox table is missing");
            foreach(var definition in prior)await MySqlSchemaValidator.ValidateTableAsync(db,definition,token);
            await ExecuteAsync(db,table.CreateSql,token);
        }
        await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        if(version>=7)return;
        query.CommandText="SELECT EXISTS(SELECT 1 FROM local_character_mail_rows)";
        if(Convert.ToInt32(await query.ExecuteScalarAsync(token))!=0)
            throw new InvalidDataException("Unmarked mailbox rows require recovery before upgrade");
    }
}
