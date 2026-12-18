using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private const string RaidCharacterIdentityTrigger = "next_raid_character_identity_insert";
    private const string RaidCharacterIdentityInsert = """
        INSERT INTO local_raid_character_identities(character_id,account) VALUES(NEW.id,NEW.account)
        """;

    private static async Task<int> ReadFormatVersionAsync(MySqlConnection db, CancellationToken token)
    {
        using var query = new MySqlCommand("SELECT format_version FROM s9a1_storage_state WHERE singleton=1", db);
        return Convert.ToInt32(await query.ExecuteScalarAsync(token));
    }

    private static async Task ValidateRaidLedgerDefinitionAsync(MySqlConnection db,
        MySqlTableDefinition legacy, bool anchorPresent, CancellationToken token)
    {
        if (anchorPresent && MySqlSchemaDefinition.RaidCharacterConstraint(legacy.Name) is not null)
        {
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaDefinition.RaidTableWithIdentity(legacy), token);
                return;
            }
            catch (InvalidDataException) { /* A resumed migration can retain this exact legacy definition. */ }
        }
        await MySqlSchemaValidator.ValidateTableAsync(db, legacy, token);
    }

    private static async Task UpgradeRaidCharacterIdentitiesAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, int marked, bool preparing, CancellationToken token)
    {
        if (marked >= 11 && !preparing || !present.ContainsKey("local_entry_accounts"))
            return;
        var identities = MySqlSchemaDefinition.RaidCharacterIdentities;
        if (!present.ContainsKey(identities.Name))
            await ExecuteAsync(db, identities.CreateSql, token);
        await MySqlSchemaValidator.ValidateTableAsync(db, identities, token);

        if (present.ContainsKey("local_entry_characters"))
            await ExecuteAsync(db, """
                INSERT INTO local_raid_character_identities(character_id,account)
                SELECT c.id,c.account FROM local_entry_characters c
                LEFT JOIN local_raid_character_identities i ON i.character_id=c.id
                WHERE i.character_id IS NULL
                """, token);

        foreach (var legacy in MySqlSchemaDefinition.RaidTables)
        {
            string? constraint = MySqlSchemaDefinition.RaidCharacterConstraint(legacy.Name);
            if (constraint is null || !present.ContainsKey(legacy.Name))
                continue;
            var current = MySqlSchemaDefinition.RaidTableWithIdentity(legacy);
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
                continue;
            }
            catch (InvalidDataException)
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, legacy, token);
            }
            // Each atomic DDL updates one unchanged historical ledger. This is
            // resumable under the stopped database's existing maintenance lock.
            await ExecuteAsync(db, $"""
                ALTER TABLE {legacy.Name} DROP FOREIGN KEY {constraint},
                    ADD CONSTRAINT {MySqlSchemaDefinition.CurrentRaidCharacterConstraint(constraint)} FOREIGN KEY (character_id)
                    REFERENCES local_raid_character_identities (character_id)
                """, token);
            await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
        }
    }

    private static async Task EnsureRaidCharacterIdentityGuardAsync(MySqlConnection db,
        bool createMissing, CancellationToken token)
    {
        using var query = new MySqlCommand("""
            SELECT EVENT_OBJECT_TABLE,EVENT_MANIPULATION,ACTION_TIMING,ACTION_STATEMENT
            FROM information_schema.TRIGGERS
            WHERE TRIGGER_SCHEMA=DATABASE() AND TRIGGER_NAME=@name
            """, db);
        query.Parameters.AddWithValue("@name", RaidCharacterIdentityTrigger);
        bool exists;
        await using (var row = await query.ExecuteReaderAsync(token))
        {
            exists = await row.ReadAsync(token);
            if (exists && (row.GetString(0) != "local_entry_characters" || row.GetString(1) != "INSERT" ||
                row.GetString(2) != "AFTER" || row.GetString(3) != RaidCharacterIdentityInsert))
                throw new InvalidDataException("Raid character identity trigger definition differs");
        }
        if (!exists)
        {
            if (!createMissing)
                throw new InvalidDataException("The raid character identity trigger is missing");
            await ExecuteAsync(db,
                $"CREATE TRIGGER {RaidCharacterIdentityTrigger} AFTER INSERT ON local_entry_characters FOR EACH ROW {RaidCharacterIdentityInsert}", token);
        }
        query.CommandText = """
            SELECT EXISTS(
                SELECT 1 FROM local_entry_characters c
                LEFT JOIN local_raid_character_identities i ON i.character_id=c.id
                WHERE i.character_id IS NULL OR i.account<>c.account)
            """;
        if (Convert.ToInt32(await query.ExecuteScalarAsync(token)) != 0)
            throw new InvalidDataException("The durable character identity registry differs from the active roster");
    }
}
