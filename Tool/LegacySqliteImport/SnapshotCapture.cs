using Microsoft.Data.Sqlite;

namespace Serve100.LegacySqliteImport;

internal sealed record SnapshotImportSource(SourceSnapshotPlan Plan, IReadOnlyDictionary<string, ImportTable> Tables,
    IReadOnlyCollection<Guid> AssetIds, IReadOnlyCollection<(long Location, long Slot)> SharedPositions);

internal interface ISnapshotCapture
{
    ISourceAssetFacts AssetFacts { get; }
    ImportTable PrepareTable(SqliteConnection db, SqliteTransaction transaction, string table,
        SourceFieldMap.Column[] columns, int[] keys);
    void AddRow(ImportTable table, object?[] fields, CancellationToken token);
}

internal sealed class SnapshotCapture : ISnapshotCapture
{
    private const int RowLimit = 4096;
    private const long ByteLimit = 64L * 1024 * 1024;
    private int _rows;
    private long _sourceBytes;
    private long _targetBytes;
    internal Dictionary<string, ImportTable> Tables { get; } = new(StringComparer.Ordinal);
    private readonly MemorySourceAssetFacts facts = new();
    ISourceAssetFacts ISnapshotCapture.AssetFacts => facts;
    internal IReadOnlyCollection<Guid> AssetIds => facts.Uids;
    internal IReadOnlyCollection<(long Location, long Slot)> SharedPositions => facts.Positions;

    ImportTable ISnapshotCapture.PrepareTable(SqliteConnection db, SqliteTransaction transaction, string table,
        SourceFieldMap.Column[] columns, int[] keys)
    {
        string[] binaryLengths = columns.Where(column => column.StorageClass != "integer")
            .Select(column => $"COALESCE(length(CAST({SourceFieldMap.Quote(column.Name)} AS BLOB)),0)").ToArray();
        string lengths = binaryLengths.Length == 0 ? "0" : string.Join('+', binaryLengths);
        using var query = db.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = $"SELECT COUNT(*),COALESCE(SUM({lengths}),0) FROM {SourceFieldMap.Quote(table)}";
        using var rows = query.ExecuteReader();
        if (!rows.Read() || rows.GetInt64(0) > RowLimit - _rows || rows.GetInt64(1) > ByteLimit - _sourceBytes)
            throw new InvalidDataException("The full snapshot rehearsal exceeds 4096 source rows or 64 MiB.");
        _sourceBytes += rows.GetInt64(1);
        var captured = SnapshotTargetMap.SourceTable(table, columns, keys);
        Tables.Add(table, captured);
        return captured;
    }

    void ISnapshotCapture.AddRow(ImportTable table, object?[] fields, CancellationToken token)
    {
        var row = new object?[fields.Length];
        for (int index = 0; index < fields.Length; index++)
        {
            row[index] = fields[index] is SourceFieldMap.Text text ? text.Utf8 : fields[index];
            if (row[index] is byte[] bytes)
                _targetBytes = checked(_targetBytes + bytes.LongLength);
        }
        if (++_rows > RowLimit || _targetBytes > ByteLimit)
            throw new InvalidDataException("The converted snapshot rehearsal exceeds 4096 source rows or 64 MiB.");
        table.Rows.Add(row);
    }

}
