using Microsoft.Data.Sqlite;

namespace Serve100.LegacySqliteImport;

internal sealed class SnapshotSpool : ISnapshotCapture, IDisposable
{
    private readonly SpoolDatabase spool;
    private readonly FoundationSpool foundation;
    private readonly DiskSourceAssetFacts facts;
    private readonly Dictionary<string, (ImportTable Table, string Query)> tables = new(StringComparer.Ordinal);
    private SqliteCommand? insert;
    private long maxMappedRowBytes;

    private SnapshotSpool(SpoolDatabase spool, FoundationSpool foundation)
    {
        this.spool = spool;
        this.foundation = foundation;
        facts = new(spool);
    }

    ISourceAssetFacts ISnapshotCapture.AssetFacts => facts;
    internal long MaxMappedRowBytes => Math.Max(maxMappedRowBytes, foundation.MaxMappedRowBytes);

    internal static SnapshotSpool Create()
    {
        var spool = SpoolDatabase.Create();
        FoundationSpool? foundation = null;
        try
        {
            foundation = FoundationSpool.Create();
            return new(spool, foundation);
        }
        catch
        {
            using (spool) foundation?.Dispose();
            throw;
        }
    }

    ImportTable ISnapshotCapture.PrepareTable(SqliteConnection db, SqliteTransaction transaction, string table,
        SourceFieldMap.Column[] columns, int[] keys)
    {
        var source = SnapshotTargetMap.SourceTable(table, columns, keys);
        if (table == "foundation_state")
        {
            ((IFoundationCapture)foundation).CheckSize(db, transaction);
            return source;
        }

        // Check raw storage lengths before asking the provider to allocate a row.
        string sizes = string.Join('+', columns.Select(column => column.StorageClass == "integer"
            ? "8" : $"COALESCE(length(CAST({Quote(column.Name)} AS BLOB)),0)"));
        using var preflight = new SqliteCommand($"""
            SELECT EXISTS(SELECT 1 FROM {Quote(table)} WHERE {sizes} > $limit)
            """, db, transaction);
        preflight.Parameters.AddWithValue("$limit", MappedBatch.RowByteLimit);
        if (preflight.ExecuteScalar() is not 0L)
            throw new InvalidDataException($"A source row in {table} exceeds 48 MiB.");

        RegisterWritable(table is "local_weapon_assets" or "local_item_assets" ? SnapshotTargetMap.AddAccountSlotColumn(source) : source);
        return source;
    }

    void ISnapshotCapture.AddRow(ImportTable source, object?[] fields, CancellationToken token)
    {
        var row = fields.Select(field => field is SourceFieldMap.Text text ? text.Utf8 : field).ToArray();
        if (source.Name == "foundation_state")
        {
            ((IFoundationCapture)foundation).Add((byte[])row[source.ColumnIndex("key")]!, (byte[])row[source.ColumnIndex("value")]!);
            return;
        }
        if (source.Name is "local_weapon_assets" or "local_item_assets")
            row = SnapshotTargetMap.AddAccountSlot(row, source.ColumnIndex("location"), source.ColumnIndex("slot"),
                item: source.Name == "local_item_assets");
        InsertRow(source.Name, row);
        if (source.Name == "local_character_receipts")
            SnapshotTargetMap.VisitReceiptIdentities((byte[])row[source.ColumnIndex("receipts_json")]!, facts.AddReceiptUid, token);
    }

    internal string[] Complete(SourceSnapshotPlan plan)
    {
        if (plan.LocalEntry is { } local)
        {
            var highWater = SnapshotTargetMap.CharacterHighWater();
            RegisterWritable(highWater);
            InsertRow(highWater.Name, ["local"u8.ToArray(), local.CharacterIdHighWater]);
            RegisterWritable(SnapshotTargetMap.ReceiptAppends());
            var uids = SnapshotTargetMap.AssetUidRegistry();
            tables.Add(uids.Name, (uids, "SELECT uid FROM fact_uid UNION SELECT uid FROM fact_receipt_uid ORDER BY uid"));
            var positions = SnapshotTargetMap.AssetPositionRegistry();
            tables.Add(positions.Name, (positions, "SELECT X'6C6F63616C',location,slot FROM fact_position ORDER BY location,slot"));
            foreach(var table in SnapshotTargetMap.EmptyRaidTables())
                if(!tables.ContainsKey(table.Name))RegisterWritable(table);
            foreach(var table in SnapshotTargetMap.EmptyAccountAndGuildTables())
                if(!tables.ContainsKey(table.Name))RegisterWritable(table);
        }
        ReleaseInsert();
        spool.Write.Commit();
        foundation.Complete();
        return SnapshotTargetMap.OrderTables(tables.Keys.Prepend("foundation_state").Prepend("foundation_key_buckets"), plan.Modules);
    }

    internal IEnumerable<MappedBatch> ReadBatches(string[] orderedTables, CancellationToken token)
    {
        long number = 0;
        foreach (var batch in foundation.ReadBatches(token))
        {
            yield return batch;
            number++;
        }
        foreach (string name in orderedTables.Skip(2))
        {
            var (table, query) = tables[name];
            foreach (var batch in MappedBatch.Split(table, ReadRows(table, query), number, token))
            {
                yield return batch;
                number++;
            }
        }
    }

    private void RegisterWritable(ImportTable table)
    {
        ReleaseInsert();
        string fields = string.Join(',', table.Columns.Select(column => Quote(column.Name)));
        string types = string.Join(',', table.Columns.Select(column => Quote(column.Name) +
            (column.Field == ImportField.Integer ? " INTEGER" : " BLOB")));
        string keys = string.Join(',', table.Keys.Select(index => Quote(table.Columns[index].Name)));
        string name = Quote(table.Name);
        using var create = new SqliteCommand($"CREATE TABLE {name}({types},PRIMARY KEY({keys})) WITHOUT ROWID",
            spool.Connection, spool.Write);
        create.ExecuteNonQuery();
        tables.Add(table.Name, (table, $"SELECT {fields} FROM {name} ORDER BY {keys}"));
        string parameters = string.Join(',', Enumerable.Range(0, table.Columns.Length).Select(index => "$p" + index));
        insert = new SqliteCommand($"INSERT INTO {name}({fields}) VALUES({parameters})", spool.Connection, spool.Write);
        for (int index = 0; index < table.Columns.Length; index++)
            insert.Parameters.Add("$p" + index, table.Columns[index].Field == ImportField.Integer ? SqliteType.Integer : SqliteType.Blob);
    }

    private void InsertRow(string table, object?[] row)
    {
        long bytes = MappedBatch.PayloadBytes(row);
        if (bytes > MappedBatch.RowByteLimit)
            throw new InvalidDataException($"A mapped row in {table} exceeds 48 MiB.");
        maxMappedRowBytes = Math.Max(maxMappedRowBytes, bytes);
        for (int index = 0; index < row.Length; index++)
            insert!.Parameters[index].Value = row[index] ?? DBNull.Value;
        if (insert!.ExecuteNonQuery() != 1)
            throw new InvalidDataException($"The disk spool did not retain a row in {table}.");
    }

    private IEnumerable<object?[]> ReadRows(ImportTable table, string sql)
    {
        using var query = new SqliteCommand(sql, spool.Connection);
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            var row = new object?[table.Columns.Length];
            for (int index = 0; index < row.Length; index++)
                if (!rows.IsDBNull(index))
                    row[index] = table.Columns[index].Field == ImportField.Integer
                        ? rows.GetInt64(index) : rows.GetFieldValue<byte[]>(index);
            yield return row;
        }
    }

    private void ReleaseInsert()
    {
        insert?.Parameters.Clear();
        insert?.Dispose();
        insert = null;
    }

    private static string Quote(string name) => SourceFieldMap.Quote(name);

    public void Dispose()
    {
        using (spool)
        using (foundation)
            ReleaseInsert();
    }
}
