namespace Serve100.LegacySqliteImport;

internal sealed record MappedBatch(long Number, ImportTable Table, object?[]? AfterKey)
{
    private const int RowLimit = 1024;
    private const long BatchByteLimit = 16L * 1024 * 1024;
    internal const long RowByteLimit = 48L * 1024 * 1024;

    internal static long PayloadBytes(object?[] row) =>
        row.Sum(field => field switch { byte[] bytes => bytes.LongLength, long => sizeof(long), _ => 0L });

    internal static IEnumerable<MappedBatch> Split(ImportTable schema, IEnumerable<object?[]> rows, long number,
        CancellationToken token)
    {
        var batch = schema with { Rows = [] };
        object?[]? afterKey = null;
        long bytes = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            long rowBytes = PayloadBytes(row);
            if (batch.Rows.Count > 0 && (batch.Rows.Count == RowLimit || bytes + rowBytes > BatchByteLimit))
            {
                yield return new(number++, batch, afterKey);
                var last = batch.Rows[^1];
                afterKey = batch.Keys.Select(index => last[index]).ToArray();
                batch = schema with { Rows = [] };
                bytes = 0;
            }
            batch.Rows.Add(row);
            bytes += rowBytes;
        }
        // Even an empty table receives a source-bound ledger entry.
        yield return new(number, batch, afterKey);
    }
}
