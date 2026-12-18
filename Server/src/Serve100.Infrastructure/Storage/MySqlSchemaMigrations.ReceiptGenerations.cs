using System.Text.RegularExpressions;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    internal const string ReceiptGenerationTable = "local_character_receipt_generations";
    private sealed record ReceiptGenerationGuard(string Name, string Table, string Event, string Statement, string Timing = "AFTER");

    private static readonly ReceiptGenerationGuard[] ReceiptGenerationGuards =
        (from table in new[] { (Name: "local_character_receipts", Prefix: "base"), (Name: "local_character_receipt_appends", Prefix: "append") }
         from operation in new[] { "INSERT", "UPDATE", "DELETE" }
         select new ReceiptGenerationGuard($"next_receipt_{table.Prefix}_{operation.ToLowerInvariant()}", table.Name, operation,
             ReceiptGenerationStatement(operation, table.Prefix == "append")))
        .Append(new ReceiptGenerationGuard("next_receipt_append_identity", "local_character_receipt_appends", "INSERT",
            "SET NEW.insert_generation=RANDOM_BYTES(32)", "BEFORE"))
        .ToArray();

    private static string ReceiptGenerationStatement(string operation, bool append, bool legacy = false)
    {
        string Reset(string row) => legacy
            ? $"INSERT INTO local_character_receipt_generations(character_id,receipt_generation) VALUES({row}.character_id,RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)"
            : $"INSERT INTO local_character_receipt_generations(character_id,receipt_generation,prefix_generation) VALUES({row}.character_id,RANDOM_BYTES(32),RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)" +
                (append && operation == "INSERT" ? "" : ",prefix_generation=RANDOM_BYTES(32)");
        // Moving a physical row must invalidate both character identities.
        return operation == "UPDATE" ? $"BEGIN {Reset("OLD")}; {Reset("NEW")}; END" : Reset(operation == "DELETE" ? "OLD" : "NEW");
    }

    // The final marker belongs to the base table. A lost generation table or
    // trigger on an already marked database is corruption, never an old schema.
    private static MySqlTableDefinition ReceiptTableBeforeGenerations(MySqlTableDefinition current) => current with
    {
        CreateSql = Regex.Replace(current.CreateSql.Replace("`generation_format` tinyint NOT NULL DEFAULT '2',", "", StringComparison.Ordinal),
            @",\s*CONSTRAINT `local_character_receipts_chk_3` CHECK \(\(`generation_format` = 2\)\)", "")
    };

    private static MySqlTableDefinition ReceiptTableBeforePrefixSeals(MySqlTableDefinition current) => current with
    {
        CreateSql = current.Name == "local_character_receipts"
            ? current.CreateSql.Replace("`generation_format` tinyint NOT NULL DEFAULT '2'", "`generation_format` tinyint NOT NULL DEFAULT '1'", StringComparison.Ordinal)
                .Replace("CHECK ((`generation_format` = 2))", "CHECK ((`generation_format` = 1))", StringComparison.Ordinal)
            : Regex.Replace(current.CreateSql, @"\s*`(?:prefix_generation|insert_generation)` binary\(32\) NOT NULL DEFAULT '[^\r\n]*',", "")
    };

    private static async Task<bool> ValidateReceiptPrefixVersionAsync(MySqlConnection db, MySqlTableDefinition current, CancellationToken token)
    {
        try { await MySqlSchemaValidator.ValidateTableAsync(db, current, token); return true; }
        catch (InvalidDataException)
        { await MySqlSchemaValidator.ValidateTableAsync(db, ReceiptTableBeforePrefixSeals(current), token); return false; }
    }

    private static async Task UpgradeReceiptGenerationsAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present,
        IReadOnlyList<MySqlTableDefinition> definitions, bool preparing, CancellationToken token)
    {
        var current = definitions.Single(table => table.Name == "local_character_receipts");
        if (!present.ContainsKey(current.Name)) return;
        int marked;
        try { marked = await ValidateReceiptPrefixVersionAsync(db, current, token) ? 2 : 1; }
        catch (InvalidDataException)
        {
            await MySqlSchemaValidator.ValidateTableAsync(db, ReceiptTableBeforeGenerations(current), token);
            marked = 0;
        }
        var generation = definitions.Single(table => table.Name == ReceiptGenerationTable);
        if (marked == 2)
        {
            // During new-schema preparation a committed CREATE prefix may not
            // have reached the derived table or triggers yet.
            if (!preparing)
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, generation, token);
                await MySqlSchemaValidator.ValidateTableAsync(db, definitions.Single(table => table.Name == "local_character_receipt_appends"), token);
                await EnsureReceiptGenerationGuardsAsync(db, false, token);
                await ValidateReceiptGenerationRowsAsync(db, token);
            }
            return;
        }
        var appends = definitions.Single(table => table.Name == "local_character_receipt_appends");
        foreach (var table in definitions.Where(table => table.Name != current.Name && table.Name != ReceiptGenerationTable && table.Name != appends.Name))
            if (!preparing || present.ContainsKey(table.Name)) await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        if (!preparing) await EnsureFateExchangeGuardsAsync(db, false, token);
        bool currentAppends = !present.ContainsKey(appends.Name) || await ValidateReceiptPrefixVersionAsync(db, appends, token);
        bool currentGeneration = false;
        if (present.ContainsKey(generation.Name)) currentGeneration = await ValidateReceiptPrefixVersionAsync(db, generation, token);
        else if (marked == 1 && !preparing) throw new InvalidDataException("The marked receipt generation history is missing.");
        var guards = await ReadReceiptGenerationGuardsAsync(db, token, allowLegacy: true);
        // Before the new column is committed, an existing generation-format-1
        // database must still have its complete published guards. Once both
        // columns exist, mixed/missing guards are a resumable DDL prefix.
        if (marked == 1 && !preparing && !currentGeneration && guards.Keys.Count(name => name != "next_receipt_append_identity") != 6)
            throw new InvalidDataException("The published receipt generation guards are missing.");
        string zero = "0x" + new string('0', 64);
        if (!currentAppends)
            await ExecuteAsync(db, $"ALTER TABLE local_character_receipt_appends ADD COLUMN insert_generation binary(32) NOT NULL DEFAULT {zero} AFTER receipts_sha256", token);
        if (!present.ContainsKey(generation.Name)) await ExecuteAsync(db, generation.CreateSql, token);
        else if (!currentGeneration)
            await ExecuteAsync(db, $"ALTER TABLE local_character_receipt_generations ADD COLUMN prefix_generation binary(32) NOT NULL DEFAULT {zero} AFTER receipt_generation", token);
        foreach (var guard in ReceiptGenerationGuards.Where(guard => !guards.TryGetValue(guard.Name, out string? statement) || statement != guard.Statement))
        {
            if (guards.ContainsKey(guard.Name)) await ExecuteAsync(db, $"DROP TRIGGER `{guard.Name}`", token);
            await ExecuteAsync(db, $"CREATE TRIGGER `{guard.Name}` {guard.Timing} {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}", token);
        }
        await EnsureReceiptGenerationGuardsAsync(db, false, token);
        // No writer exists under this maintenance advisory lock. Backfill only
        // missing seals; retries preserve already generated token bytes.
        await ExecuteAsync(db, """
            INSERT INTO local_character_receipt_generations(character_id,receipt_generation,prefix_generation)
            SELECT r.character_id,RANDOM_BYTES(32),RANDOM_BYTES(32) FROM local_character_receipts r
            LEFT JOIN local_character_receipt_generations g ON g.character_id=r.character_id
            WHERE g.character_id IS NULL
            """, token);
        await ValidateReceiptGenerationRowsAsync(db, token);
        if (marked == 0) await ExecuteAsync(db, """
            ALTER TABLE local_character_receipts
              ADD COLUMN generation_format tinyint NOT NULL DEFAULT '2' AFTER append_format,
              ADD CONSTRAINT local_character_receipts_chk_3 CHECK ((generation_format = 2))
            """, token);
        else
        {
            // DROP CHECK, row change and final CHECK are independently durable
            // DDL. Keep the original marker intact by replacing it atomically.
            await ExecuteAsync(db, """
                ALTER TABLE local_character_receipts
                  DROP CHECK local_character_receipts_chk_3, DROP COLUMN generation_format,
                  ADD COLUMN generation_format tinyint NOT NULL DEFAULT '2' AFTER append_format,
                  ADD CONSTRAINT local_character_receipts_chk_3 CHECK ((generation_format = 2))
                """, token);
        }
        await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
    }

    private static async Task ValidateReceiptGenerationRowsAsync(MySqlConnection db, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM local_character_receipts r
            LEFT JOIN local_character_receipt_generations g ON g.character_id=r.character_id
            WHERE g.character_id IS NULL
            """;
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 0)
            throw new InvalidDataException("A permanent receipt history is missing its generation seal.");
    }

    private static async Task EnsureReceiptGenerationGuardsAsync(MySqlConnection db, bool createMissing, CancellationToken token)
    {
        var present = await ReadReceiptGenerationGuardsAsync(db, token);
        if (present.Count == ReceiptGenerationGuards.Length) return;
        if (!createMissing) throw new InvalidDataException("The MySQL receipt generation guards are missing or hidden from maintenance.");
        foreach (var guard in ReceiptGenerationGuards.Where(guard => !present.ContainsKey(guard.Name)))
            await ExecuteAsync(db, $"CREATE TRIGGER `{guard.Name}` {guard.Timing} {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}", token);
        if ((await ReadReceiptGenerationGuardsAsync(db, token)).Count != ReceiptGenerationGuards.Length)
            throw new InvalidDataException("The MySQL receipt generation guards could not be verified.");
    }

    private static async Task<Dictionary<string, string>> ReadReceiptGenerationGuardsAsync(MySqlConnection db, CancellationToken token, bool allowLegacy = false)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT TRIGGER_NAME,EVENT_MANIPULATION,EVENT_OBJECT_TABLE,ACTION_ORDER,ACTION_ORIENTATION,ACTION_TIMING,ACTION_STATEMENT
            FROM information_schema.TRIGGERS
            WHERE CAST(TRIGGER_SCHEMA AS BINARY)=CAST(DATABASE() AS BINARY)
              AND (CAST(EVENT_OBJECT_TABLE AS BINARY) IN (_binary'local_character_receipts',_binary'local_character_receipt_appends')
                OR LEFT(TRIGGER_NAME,13)='next_receipt_')
            """;
        await using var rows = await command.ExecuteReaderAsync(token);
        var present = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await rows.ReadAsync(token))
        {
            string name = rows.GetString(0);
            var expected = ReceiptGenerationGuards.SingleOrDefault(guard => guard.Name == name);
            if (expected is null || rows.GetString(1) != expected.Event || rows.GetString(2) != expected.Table ||
                rows.GetInt32(3) != 1 || rows.GetString(4) != "ROW" || rows.GetString(5) != expected.Timing ||
                (rows.GetString(6) != expected.Statement && (!allowLegacy || expected.Timing != "AFTER" ||
                    rows.GetString(6) != ReceiptGenerationStatement(expected.Event, expected.Table == "local_character_receipt_appends", legacy: true))) ||
                !present.TryAdd(name, rows.GetString(6)))
                throw new InvalidDataException("The MySQL receipt generation guard definitions differ from the supported baseline.");
        }
        return present;
    }
}
