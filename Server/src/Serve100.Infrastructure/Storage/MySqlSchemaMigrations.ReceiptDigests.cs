using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeReceiptDigestsAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present,
        IReadOnlyList<MySqlTableDefinition> definitions, bool preparing, CancellationToken token)
    {
        var pending = new List<MySqlTableDefinition>();
        // Validate the complete supported catalog before the first digest DDL.
        // A committed ALTER is atomic per table, so either table may already
        // have both generated columns after interrupted maintenance.
        foreach (var table in definitions)
        {
            // The following explicit migration owns this derived table.
            if (table.Name == ReceiptGenerationTable) continue;
            if (preparing && !present.ContainsKey(table.Name)) continue;
            if (table.Name is "local_character_receipts" or "local_character_receipt_appends")
            {
                if (!await ValidateReceiptDigestVersionAsync(db, table, token)) pending.Add(table);
            }
            else await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        }
        if (pending.Count > 0 && !preparing)
            await EnsureFateExchangeGuardsAsync(db, createMissing: false, token);
        foreach (var table in pending)
        {
            // The maintenance connection already owns the writer advisory lock.
            // MySQL derives both values from the existing LONGBLOB bytes and
            // keeps them coherent for every subsequent write, including SQL edits.
            await ExecuteAsync(db, $"""
                ALTER TABLE `{table.Name}`
                  ADD COLUMN receipts_length bigint unsigned GENERATED ALWAYS AS (octet_length(receipts_json)) STORED AFTER receipts_json,
                  ADD COLUMN receipts_sha256 binary(32) GENERATED ALWAYS AS (unhex(sha2(receipts_json,256))) STORED AFTER receipts_length
                """, token);
            await ValidateReceiptDigestVersionAsync(db, table, token);
        }
    }

    private static async Task<bool> ValidateReceiptDigestVersionAsync(MySqlConnection db, MySqlTableDefinition current, CancellationToken token)
    {
        try { await MySqlSchemaValidator.ValidateTableAsync(db, current, token); return true; }
        catch (InvalidDataException)
        {
            try { await MySqlSchemaValidator.ValidateTableAsync(db, ReceiptTableBeforePrefixSeals(current), token); return true; }
            catch (InvalidDataException) { }
            if (current.Name == "local_character_receipts")
            {
                try { await MySqlSchemaValidator.ValidateTableAsync(db, ReceiptTableBeforeGenerations(current), token); return true; }
                catch (InvalidDataException) { }
            }
            await MySqlSchemaValidator.ValidateTableAsync(db, ReceiptTableBeforeDigests(current.Name), token);
            return false;
        }
    }

    private static MySqlTableDefinition ReceiptTableBeforeDigests(string name) => name switch
    {
        "local_character_receipts" => new(name, """
            CREATE TABLE `local_character_receipts` (
              `character_id` bigint NOT NULL,
              `receipts_json` longblob NOT NULL DEFAULT (0x7b7d),
              `append_format` tinyint NOT NULL DEFAULT '2',
              PRIMARY KEY (`character_id`),
              CONSTRAINT `fk_character_receipts_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_character_receipts_chk_1` CHECK (json_valid(convert(`receipts_json` using utf8mb4))),
              CONSTRAINT `local_character_receipts_chk_2` CHECK ((`append_format` = 2))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        "local_character_receipt_appends" => new(name, """
            CREATE TABLE `local_character_receipt_appends` (
              `character_id` bigint NOT NULL,
              `append_no` int NOT NULL,
              `receipts_json` longblob NOT NULL,
              PRIMARY KEY (`character_id`,`append_no`),
              CONSTRAINT `fk_receipt_appends_base` FOREIGN KEY (`character_id`) REFERENCES `local_character_receipts` (`character_id`),
              CONSTRAINT `ck_receipt_appends_json` CHECK (json_valid(convert(`receipts_json` using utf8mb4))),
              CONSTRAINT `ck_receipt_appends_number` CHECK ((`append_no` > 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}
