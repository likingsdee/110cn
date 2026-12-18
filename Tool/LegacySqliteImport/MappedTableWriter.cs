using MySqlConnector;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal static class MappedTableWriter
{
    internal static async Task WriteAsync(MySqlConnection db, MySqlTransaction transaction, ImportTable[] tables,
        CancellationToken token, bool prepare = false)
    {
        foreach (var table in tables)
        {
            var columns = table.Columns.Select((column, index) => (Column: column, Index: index))
                .Where(entry => !entry.Column.Generated).ToArray();
            string names = string.Join(',', columns.Select(entry => ImportTable.Quote(entry.Column.Name)));
            string parameters = string.Join(',', Enumerable.Range(0, columns.Length).Select(index => "@p" + index));
            using var command = new MySqlCommand($"INSERT INTO {ImportTable.Quote(table.Name)}({names}) VALUES({parameters})", db, transaction);
            var bindings = columns.Select((entry, index) => command.Parameters.Add("@p" + index, entry.Column.Field switch
            {
                ImportField.Integer => MySqlDbType.Int64,
                ImportField.Unicode => MySqlDbType.VarChar,
                _ => MySqlDbType.LongBlob
            })).ToArray();
            if (prepare && table.Rows.Count != 0)
                await command.PrepareAsync(token);
            bool characters=table.Name=="local_entry_characters";
            int idColumn=characters?table.ColumnIndex("id"):-1;
            int profileColumn=characters?table.ColumnIndex("gameplay_json"):-1;
            foreach (var row in table.Rows)
            {
                for (int index = 0; index < columns.Length; index++)
                {
                    var entry = columns[index];
                    object? value = row[entry.Index];
                    bindings[index].Value = entry.Column.Field == ImportField.Unicode && value is byte[] utf8
                        ? SourceSnapshotPlanner.StrictUtf8.GetString(utf8) : value ?? DBNull.Value;
                }
                if (await command.ExecuteNonQueryAsync(token) != 1)
                    throw new InvalidDataException($"Mapped write did not insert exactly one row in {table.Name}.");
                if (characters)
                {
                    // The role and its derived auction rows publish in the same import batch.
                    // A retry can verify the closed prefix without rewriting it or needing DELETE.
                    using var profile=JsonDocument.Parse((byte[])row[profileColumn]!);
                    if (profile.RootElement.TryGetProperty("Auction",out var ledger))
                    {
                        var auction=ledger.Deserialize<LocalAuctionState>() ?? throw new InvalidDataException("Auction source ledger is null.");
                        await MySqlAuctionIndex.WriteDeltaAsync(db,transaction,checked((ushort)(long)row[idColumn]!),LocalAuctionState.Empty,auction,token);
                    }
                }
            }
        }
    }

    internal static async Task VerifyAsync(MySqlConnection db, MySqlTransaction transaction, ImportTable[] tables, CancellationToken token)
    {
        foreach (var table in tables)
        {
            using var query = new MySqlCommand("", db, transaction);
            await VerifyRowsAsync(query, table, "", token);
        }
    }

    internal static async Task VerifyBatchAsync(MySqlConnection db, MySqlTransaction transaction, ImportTable table,
        object?[]? afterKey, CancellationToken token)
    {
        if (table.Rows.Count == 0)
            return; // Empty tables are verified by the target prefix row counts.

        using var query = new MySqlCommand("", db, transaction);
        var last = table.Rows[^1];
        object?[] through = table.Keys.Select(index => last[index]).ToArray();
        string where = " WHERE " + Boundary("end", through, "<", inclusive: true);
        if (afterKey is not null)
            where += " AND " + Boundary("start", afterKey, ">", inclusive: false);
        await VerifyRowsAsync(query, table, where, token);

        string Boundary(string prefix, object?[] values, string comparison, bool inclusive)
        {
            var equalities = new List<string>();
            var alternatives = new List<string>();
            for (int index = 0; index < table.Keys.Length; index++)
            {
                string key = ImportTable.Quote(table.Columns[table.Keys[index]].Name);
                string parameter = "@" + prefix + index;
                query.Parameters.Add(parameter, values[index] is long ? MySqlDbType.Int64 : MySqlDbType.VarBinary)
                    .Value = values[index];
                string op = inclusive && index == table.Keys.Length - 1 ? comparison + "=" : comparison;
                alternatives.Add("(" + string.Join(" AND ", equalities.Append(key + op + parameter)) + ")");
                equalities.Add(key + "=" + parameter);
            }
            return "(" + string.Join(" OR ", alternatives) + ")";
        }
    }

    private static async Task VerifyRowsAsync(MySqlCommand query, ImportTable table, string where, CancellationToken token)
    {
        string fields = string.Join(',', table.Columns.Select(column => column.Field == ImportField.Unicode
            ? $"CAST({ImportTable.Quote(column.Name)} AS BINARY)" : ImportTable.Quote(column.Name)));
        string keys = string.Join(',', table.Keys.Select(index => ImportTable.Quote(table.Columns[index].Name)));
        query.CommandText = $"SELECT {fields} FROM {ImportTable.Quote(table.Name)}{where} ORDER BY {keys}";
        await using var rows = await query.ExecuteReaderAsync(token);
        for (int ordinal = 0; ordinal < table.Rows.Count; ordinal++)
        {
            if (!await rows.ReadAsync(token))
                throw new InvalidDataException($"Mapped readback ended early for {table.Name}.");
            var expected = table.Rows[ordinal];
            for (int index = 0; index < table.Columns.Length; index++)
            {
                object? value = expected[index];
                bool matches = rows.IsDBNull(index) ? value is null : value switch
                {
                    long number => rows.GetInt64(index) == number,
                    byte[] bytes => MatchesBytes(rows, index, bytes),
                    _ => false
                };
                if (!matches)
                    throw new InvalidDataException($"Mapped readback differs at {table.Name}.{table.Columns[index].Name}, ordered row {ordinal + 1}.");
            }
        }
        if (await rows.ReadAsync(token))
            throw new InvalidDataException($"Mapped readback contains unexpected rows in {table.Name}.");
    }

    private static bool MatchesBytes(MySqlDataReader rows, int ordinal, byte[] expected)
    {
        const int chunkSize = 64 * 1024;
        if (expected.Length <= chunkSize)
            return rows.GetFieldValue<byte[]>(ordinal).AsSpan().SequenceEqual(expected);
        if (rows.GetBytes(ordinal, 0, null, 0, 0) != expected.LongLength)
            return false;
        var buffer = new byte[chunkSize];
        for (int offset = 0; offset < expected.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, expected.Length - offset);
            if (rows.GetBytes(ordinal, offset, buffer, 0, count) != count ||
                !buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan(offset, count)))
                return false;
        }
        return true;
    }
}
