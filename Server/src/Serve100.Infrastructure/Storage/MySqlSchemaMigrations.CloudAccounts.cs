using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task RequireFreshCloudPreparationAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, MySqlTableDefinition[] definitions,
        string manifest, Guid? expectedDatabaseId, CancellationToken token)
    {
        if (!MySqlReleaseInitialization.IsReleaseManifest(manifest))
            throw new InvalidDataException("Fresh cloud preparation requires the release module manifest.");
        if (present.Count == 0)
            return;
        // Every existing object must already have the current published definition.
        // This check runs under the maintenance lock before any DDL or state write.
        foreach (var table in definitions.Prepend(StateTable).Where(table => present.ContainsKey(table.Name)))
            await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        var state = await ReadStateAsync(db, transaction, " FOR UPDATE", token);
        if (state is null)
        {
            if (present.Count != 1 || !present.ContainsKey(StateTable.Name) || expectedDatabaseId is not null)
                throw new InvalidDataException("Fresh cloud preparation found unowned schema objects.");
            return;
        }
        if (state.Modules != manifest || expectedDatabaseId is Guid id && state.DatabaseId != id || state.WriterConnection is not null)
            throw new InvalidDataException("Fresh cloud preparation found a different database or existing writer.");
        if (state.Phase is MySqlStoragePhase.Preparing or MySqlStoragePhase.SchemaReady)
        {
            if (state.WriterGeneration != 0 || state.WriteAdmissionOpened)
                throw new InvalidDataException("Fresh cloud preparation found an existing writer generation.");
            foreach (var table in definitions.Where(table => present.ContainsKey(table.Name) && table.Name != CloudAccountSchema.TableName))
            {
                string rows=table.Name=="local_guild_state"?"SELECT COUNT(*) FROM local_guild_state WHERE singleton<>1 OR high_water<>0":$"SELECT COUNT(*) FROM `{table.Name}`";
                using var count = new MySqlCommand(rows, db, transaction);
                if (Convert.ToInt64(await count.ExecuteScalarAsync(token)) != 0)
                    throw new InvalidDataException("Fresh cloud preparation requires empty business tables.");
            }
            return;
        }
        bool validated = state.Phase == MySqlStoragePhase.Validated && state.WriterGeneration == 0 && !state.WriteAdmissionOpened;
        bool activated = state.Phase == MySqlStoragePhase.Active && state.WriterGeneration == 1 && state.WriteAdmissionOpened;
        if ((!validated && !activated) || present.Count != definitions.Length + 1)
            throw new InvalidDataException("Fresh cloud preparation refuses a used or imported database.");
        await MySqlReleaseInitialization.VerifyPristineAsync(db, transaction,
            MySqlReleaseInitialization.CreateMarker(state.DatabaseId), activated ? 2 : 1, token);
    }

    // V2 keeps the storage lifecycle format intact. Exact table definitions distinguish
    // account schema versions and make the two MySQL atomic DDL steps restartable.
    private static async Task UpgradeCloudAccountsV2Async(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, CancellationToken token)
    {
        foreach (string name in new[] { "local_entry_accounts", "local_entry_characters" })
        {
            if (!present.ContainsKey(name))
                continue;
            MySqlTableDefinition current = MySqlSchemaDefinition.CloudAccountsV2.Single(table => table.Name == name);
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* A published older account schema still has an explicit upgrade path. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* Extended cargo capacity step owns the later character column and CHECK. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* Continue only with another exact published schema. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildServicesLocalEntry.Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* Continue only with another exact published schema. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildCargoLocalEntry.Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* Continue only with another exact published schema. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildLocalEntry.Single(table=>table.Name==name),token);
                continue;
            }
            catch(InvalidDataException){/* The guild marker is installed after the historical account upgrade. */}
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
                continue;
            }
            catch (InvalidDataException)
            {
                // Only the published V1 definition authorizes an ALTER. A partial
                // or manually changed definition must fail validation.
                await MySqlSchemaValidator.ValidateTableAsync(db,
                    MySqlSchemaDefinition.LocalEntryV1.Single(table => table.Name == name), token);
            }
            string sql = name == "local_entry_accounts"
                ? "ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_1, " +
                    "ADD CONSTRAINT local_entry_accounts_chk_1 " + MySqlSchemaDefinition.CloudAccountCheck +
                    ", ADD UNIQUE KEY next_account_owner(owner)"
                : "ALTER TABLE local_entry_characters DROP INDEX next_character_account_name, " +
                    "ADD UNIQUE KEY next_character_global_name(name_key)";
            await ExecuteAsync(db, sql, token);
            await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
        }
    }
}
