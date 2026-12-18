using System.Text.RegularExpressions;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaValidator
{
    private const string CatalogSql = """
        SELECT TABLE_NAME,TABLE_TYPE,ENGINE
        FROM information_schema.TABLES
        WHERE CAST(TABLE_SCHEMA AS BINARY)=CAST(DATABASE() AS BINARY)
        """;

    public static async Task<IReadOnlyDictionary<string, (string Type, string? Engine)>> ReadTablesAsync(
        MySqlConnection connection, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = CatalogSql;
        await using var reader = await command.ExecuteReaderAsync(token);
        var tables = new Dictionary<string, (string Type, string? Engine)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(token))
            tables.Add(reader.GetString(0), (reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return tables;
    }

    public static async Task ValidateTableAsync(MySqlConnection connection, MySqlTableDefinition table, CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = CatalogSql + "\nAND CAST(TABLE_NAME AS BINARY)=CAST(@name AS BINARY)";
        command.Parameters.Add("@name", MySqlDbType.VarChar).Value = table.Name;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token))
                throw new InvalidDataException($"Missing MySQL table: {table.Name}.");
            if (reader.GetString(1) != "BASE TABLE" || reader.IsDBNull(2) || reader.GetString(2) != "InnoDB")
                throw new InvalidDataException($"Unexpected MySQL table type or engine: {table.Name}.");
        }

        // SHOW CREATE includes ordered columns, defaults, indexes and check enforcement
        // in one server-produced definition. Enable consistent quoting for identifiers.
        command.Parameters.Clear();
        command.CommandText = "SET SESSION sql_quote_show_create = 1";
        await command.ExecuteNonQueryAsync(token);
        command.CommandText = "SHOW CREATE TABLE `" + table.Name.Replace("`", "``", StringComparison.Ordinal) + "`";
        await using var definition = await command.ExecuteReaderAsync(token);
        if (!await definition.ReadAsync(token))
            throw new InvalidDataException($"MySQL table definition differs from the supported baseline: {table.Name}.");
        string actual = Normalize(definition.GetString(1));
        string expected = Normalize(table.CreateSql);
        if (actual != expected && !MatchesClient110SchemaExtension(table.Name, actual, expected))
            throw new InvalidDataException($"MySQL table definition differs from the supported baseline: {table.Name}.");
    }

    internal static bool MatchesClient110SchemaExtension(string tableName, string actual, string expected)
    {
        if (tableName == "local_entry_characters"
            && actual == expected.Replace("CHECK ((`job` between 0 and 15))", "CHECK ((`job` between 0 and 16))", StringComparison.Ordinal))
            return true;
        if (tableName == "local_item_assets"
            && actual == expected.Replace(
                "CHECK ((`location` in (0,2,3,7,12,38,44,45,47,48,255)))",
                "CHECK ((`location` in (0,2,3,7,12,38,44,45,47,48,49,255)))",
                StringComparison.Ordinal))
            return true;
        if (tableName == "local_weapon_assets")
        {
            string extended = expected
                .Replace("CHECK ((`location` in (0,2,3,12,255)))", "CHECK ((`location` in (0,2,3,12,49,255)))", StringComparison.Ordinal)
                .Replace(
                    "or ((`location` = 255) and (`slot` between 0 and 65535))))",
                    "or ((`location` = 49) and (`slot` between 0 and 7)) or ((`location` = 255) and (`slot` between 0 and 65535))))",
                    StringComparison.Ordinal);
            if (actual == extended
                || actual == extended
                    .Replace("_utf8mb4'^[0-9A-Fa-f]{32}$'", "_ascii'^[0-9A-Fa-f]{32}$'", StringComparison.Ordinal)
                    .Replace("_utf8mb4'^[0-9A-Fa-f]{64}$'", "_ascii'^[0-9A-Fa-f]{64}$'", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string Normalize(string sql)
    {
        string definition = AllocationCounter().Replace(sql.Trim().TrimEnd(';'), "");
        return SqlWhitespace().Replace(definition, match =>
            char.IsWhiteSpace(match.ValueSpan[0]) ? " " : match.Value);
    }

    // Match the table option only at the end, never the same text inside a literal.
    [GeneratedRegex(@"(?<=\) ENGINE=InnoDB) AUTO_INCREMENT=[0-9]+(?= DEFAULT CHARSET=\w+(?: COLLATE=\w+)?(?: COMMENT='(?:''|\\.|[^'\\])*')?$)")]
    private static partial Regex AllocationCounter();

    [GeneratedRegex(@"'(?:''|\\.|[^'\\])*'|`(?:``|[^`])*`|\s+")]
    private static partial Regex SqlWhitespace();
}
