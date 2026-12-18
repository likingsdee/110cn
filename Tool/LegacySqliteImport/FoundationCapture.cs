using Microsoft.Data.Sqlite;

namespace Serve100.LegacySqliteImport;

internal sealed record FoundationSourceRow(byte[] Key, byte[] Value);
internal sealed record FoundationSource(SourceSnapshotPlan Plan, IReadOnlyList<FoundationSourceRow> Rows);

internal interface IFoundationCapture
{
    void CheckSize(SqliteConnection db, SqliteTransaction transaction);
    void Add(byte[] key, byte[] value);
}

internal sealed class FoundationCapture : IFoundationCapture
{
    private const int RowLimit = 4096;
    private const int ByteLimit = 16 * 1024 * 1024;
    private readonly List<FoundationSourceRow> _rows = [];
    private long _bytes;
    internal IReadOnlyList<FoundationSourceRow> Rows => _rows;

    void IFoundationCapture.CheckSize(SqliteConnection db, SqliteTransaction transaction)
    {
        using var query = db.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = """
            SELECT COUNT(*),COALESCE(SUM(length(CAST("key" AS BLOB))+length(CAST("value" AS BLOB))),0)
            FROM foundation_state
            """;
        using var row = query.ExecuteReader();
        if (!row.Read() || row.GetInt64(0) > RowLimit || row.GetInt64(1) > ByteLimit)
            throw new InvalidDataException("The Foundation rehearsal batch exceeds 4096 rows or 16 MiB.");
    }

    void IFoundationCapture.Add(byte[] key, byte[] value)
    {
        _bytes = checked(_bytes + key.LongLength + value.LongLength);
        if (key.Length == 0 || _rows.Count >= RowLimit || _bytes > ByteLimit)
            throw new InvalidDataException("The Foundation rehearsal key or UTF-8 batch size is invalid.");
        _rows.Add(new(key, value));
    }
}
