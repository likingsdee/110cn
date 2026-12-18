using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeReceiptAppendsAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, bool preparing, CancellationToken token)
    {
        const string name = "local_character_receipt_appends";
        var definitions = MySqlSchemaDefinition.ForModule("local-entry");
        if (!present.ContainsKey(MySqlSchemaDefinition.RaidCharacterIdentities.Name))
            definitions = MySqlSchemaDefinition.BeforeRaidCharacterIdentities(definitions);
        var current = definitions.Single(table => table.Name == "local_character_receipts");
        if (!present.ContainsKey(current.Name)) return;
        bool marked;
        try { await ValidateReceiptDigestVersionAsync(db, current, token); marked = true; }
        catch (InvalidDataException)
        {
            await MySqlSchemaValidator.ValidateTableAsync(db, LegacyReceiptBase(), token);
            marked = false;
        }
        if (marked)
        {
            // A marked active database has already used append storage. Never
            // mistake a missing/restored-away history table for an old version.
            if (!preparing) await ValidateReceiptDigestVersionAsync(db, definitions.Single(table => table.Name == name), token);
            return;
        }
        // PrepareAsync owns the writer/maintenance advisory lock. Validate the
        // recognized prior schema before upgrade DDL; no history is rewritten.
        foreach (var table in definitions.Where(table => table != MySqlSchemaDefinition.RentalBalance
            &&table!=MySqlSchemaDefinition.ReceiptArchive&&table!=MySqlSchemaDefinition.QuickChat&&table!=MySqlSchemaDefinition.AssetIdentityLookup&&table!=MySqlSchemaDefinition.MailboxRows&&!MySqlSchemaDefinition.AuctionIndexTables.Contains(table)&&!MySqlSchemaDefinition.Format5Tables.Contains(table)&&table.Name != name && table.Name != current.Name && table.Name != ReceiptGenerationTable))
            if (!preparing || present.ContainsKey(table.Name)) await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        if (!present.ContainsKey(name)) await ExecuteAsync(db, definitions.Single(table => table.Name == name).CreateSql, token);
        await ValidateReceiptDigestVersionAsync(db, definitions.Single(table => table.Name == name), token);
        using var count = db.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM local_character_receipt_appends";
        if (Convert.ToInt64(await count.ExecuteScalarAsync(token)) != 0)
            throw new InvalidDataException("Unmarked receipt append history cannot be upgraded.");
        await ExecuteAsync(db, """
            ALTER TABLE local_character_receipts
              ADD COLUMN append_format tinyint NOT NULL DEFAULT '2' AFTER receipts_json,
              ADD CONSTRAINT local_character_receipts_chk_2 CHECK ((append_format = 2))
            """, token);
        await ValidateReceiptDigestVersionAsync(db, current, token);
    }

    internal static MySqlTableDefinition LegacyReceiptBase() => new("local_character_receipts", """
        CREATE TABLE `local_character_receipts` (
          `character_id` bigint NOT NULL,
          `receipts_json` longblob NOT NULL DEFAULT (0x7b7d),
          PRIMARY KEY (`character_id`),
          CONSTRAINT `fk_character_receipts_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
          CONSTRAINT `local_character_receipts_chk_1` CHECK (json_valid(convert(`receipts_json` using utf8mb4)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}
