using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Serve100.LegacySqliteImport;

// Disposable, derived storage. Each invocation rebuilds it from the held seal.
internal sealed class FoundationSpool : IFoundationCapture, IDisposable
{
    private const int BucketBytes = 32;
    private const int MappedOverhead = BucketBytes + sizeof(long);
    private readonly SpoolDatabase spool;
    private readonly SqliteCommand insert;
    internal long MaxMappedRowBytes { get; private set; }

    private FoundationSpool(SpoolDatabase spool)
    {
        this.spool = spool;
        using var setup = spool.Connection.CreateCommand();
        setup.Transaction = spool.Write;
        setup.CommandText = """
            CREATE TABLE spool(key_hash BLOB NOT NULL, key BLOB NOT NULL, value BLOB NOT NULL,
                PRIMARY KEY(key_hash,key)) WITHOUT ROWID;
            """;
        setup.ExecuteNonQuery();
        insert = spool.Connection.CreateCommand();
        insert.Transaction = spool.Write;
        insert.CommandText = "INSERT INTO spool VALUES($hash,$key,$value)";
        insert.Parameters.Add("$hash", SqliteType.Blob);
        insert.Parameters.Add("$key", SqliteType.Blob);
        insert.Parameters.Add("$value", SqliteType.Blob);
    }

    internal static FoundationSpool Create()
    {
        var spool = SpoolDatabase.Create();
        try { return new(spool); }
        catch { spool.Dispose(); throw; }
    }

    void IFoundationCapture.CheckSize(SqliteConnection source, SqliteTransaction transaction)
    {
        using var query = source.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = """
            SELECT EXISTS(SELECT 1 FROM foundation_state
                WHERE length(CAST("key" AS BLOB))+length(CAST("value" AS BLOB)) > $limit)
            """;
        query.Parameters.AddWithValue("$limit", MappedBatch.RowByteLimit);
        if (query.ExecuteScalar() is not 0L)
            throw new InvalidDataException("A Foundation source row exceeds 48 MiB.");
    }

    void IFoundationCapture.Add(byte[] key, byte[] value)
    {
        long rowBytes = key.LongLength + value.LongLength + MappedOverhead;
        if (key.Length == 0 || rowBytes > MappedBatch.RowByteLimit)
            throw new InvalidDataException("A Foundation row has an empty key or exceeds the 48 MiB mapped limit.");
        MaxMappedRowBytes = Math.Max(MaxMappedRowBytes, rowBytes);
        insert.Parameters["$hash"].Value = SHA256.HashData(key);
        insert.Parameters["$key"].Value = key;
        insert.Parameters["$value"].Value = value;
        if (insert.ExecuteNonQuery() != 1)
            throw new InvalidDataException("The Foundation spool did not retain the source row.");
    }

    internal void Complete()
    {
        spool.Write.Commit();
        insert.Parameters.Clear();
        insert.Dispose();
    }

    internal IEnumerable<MappedBatch> ReadBatches(CancellationToken token)
    {
        long number = 0;
        foreach (bool buckets in new[] { true, false })
        {
            var table = buckets ? SnapshotTargetMap.FoundationBuckets() : SnapshotTargetMap.FoundationState();
            foreach (var batch in MappedBatch.Split(table, ReadRows(buckets), number, token))
            {
                yield return batch;
                number++;
            }
        }
    }

    private IEnumerable<object?[]> ReadRows(bool buckets)
    {
        using var query = spool.Connection.CreateCommand();
        query.CommandText = buckets
            ? "SELECT DISTINCT key_hash FROM spool ORDER BY key_hash"
            : "SELECT key_hash,key,value FROM spool ORDER BY key_hash,key";
        using var rows = query.ExecuteReader();
        byte[]? previousHash = null;
        long ordinal = 0;
        while (rows.Read())
        {
            byte[] hash = rows.GetFieldValue<byte[]>(0);
            if (buckets)
            {
                yield return [hash];
                continue;
            }
            ordinal = hash.AsSpan().SequenceEqual(previousHash) ? checked(ordinal + 1) : 1;
            previousHash = hash;
            yield return [hash, ordinal, rows.GetFieldValue<byte[]>(1), rows.GetFieldValue<byte[]>(2)];
        }
    }

    public void Dispose()
    {
        using (spool) insert.Dispose();
    }
}
