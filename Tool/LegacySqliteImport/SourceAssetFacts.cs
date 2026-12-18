using Microsoft.Data.Sqlite;

namespace Serve100.LegacySqliteImport;

internal sealed record SourceAssetSummary(int Uids, int Positions, uint MaxPetSerial);

internal interface ISourceAssetFacts
{
    bool AddUid(Guid uid, bool physical);
    void AddFateGrant(Guid uid);
    bool AddPetSerial(uint serial);
    bool AddPosition(long location, long slot);
    SourceAssetSummary Finish();
}

internal sealed class MemorySourceAssetFacts : ISourceAssetFacts
{
    private readonly HashSet<Guid> physical = [];
    private readonly List<Guid> fate = [];
    private readonly HashSet<uint> pets = [];
    internal HashSet<Guid> Uids { get; } = [];
    internal HashSet<(long Location, long Slot)> Positions { get; } = [];

    public bool AddUid(Guid uid, bool physical)
    {
        if (uid == Guid.Empty || !Uids.Add(uid))
            return false;
        if (physical)
            this.physical.Add(uid);
        return true;
    }

    public void AddFateGrant(Guid uid) => fate.Add(uid);
    public bool AddPetSerial(uint serial) => pets.Add(serial);
    public bool AddPosition(long location, long slot) => Positions.Add((location, slot));

    public SourceAssetSummary Finish()
    {
        foreach (Guid uid in fate)
            if (!physical.Contains(uid) && !AddUid(uid, physical: false))
                throw new InvalidDataException("An asset UID is empty or duplicated across owners.");
        return new(Uids.Count, Positions.Count, pets.Count == 0 ? 0 : pets.Max());
    }
}

internal sealed class DiskSourceAssetFacts : ISourceAssetFacts
{
    private readonly SpoolDatabase spool;

    internal DiskSourceAssetFacts(SpoolDatabase spool)
    {
        this.spool = spool;
        using var create = Command("""
            CREATE TABLE fact_uid(uid BLOB PRIMARY KEY CHECK(uid<>zeroblob(16)),physical INTEGER NOT NULL) WITHOUT ROWID;
            CREATE TABLE fact_fate(uid BLOB NOT NULL);
            CREATE TABLE fact_receipt_uid(uid BLOB PRIMARY KEY) WITHOUT ROWID;
            CREATE TABLE fact_pet(serial INTEGER PRIMARY KEY);
            CREATE TABLE fact_position(location INTEGER,slot INTEGER,PRIMARY KEY(location,slot)) WITHOUT ROWID;
            """);
        create.ExecuteNonQuery();
    }

    public bool AddUid(Guid uid, bool physical) =>
        uid != Guid.Empty && Insert("INSERT OR IGNORE INTO fact_uid VALUES($first,$second)", uid.ToByteArray(bigEndian: true), physical ? 1 : 0);

    public void AddFateGrant(Guid uid) => Insert("INSERT INTO fact_fate VALUES($first)", uid.ToByteArray(bigEndian: true));
    public bool AddPetSerial(uint serial) => Insert("INSERT OR IGNORE INTO fact_pet VALUES($first)", (long)serial);
    public bool AddPosition(long location, long slot) => Insert("INSERT OR IGNORE INTO fact_position VALUES($first,$second)", location, slot);
    internal void AddReceiptUid(Guid uid) => Insert("INSERT OR IGNORE INTO fact_receipt_uid VALUES($first)", uid.ToByteArray(bigEndian: true));

    public SourceAssetSummary Finish()
    {
        using var addFate = Command("""
            INSERT INTO fact_uid(uid,physical)
            SELECT fate.uid,0 FROM fact_fate AS fate
            WHERE NOT EXISTS(SELECT 1 FROM fact_uid AS known WHERE known.uid=fate.uid AND known.physical=1);
            """);
        try { addFate.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new InvalidDataException("An asset UID is empty or duplicated across owners.", error);
        }
        using var summary = Command("""
            SELECT (SELECT COUNT(*) FROM fact_uid),(SELECT COUNT(*) FROM fact_position),
                   (SELECT COALESCE(MAX(serial),0) FROM fact_pet);
            """);
        using var rows = summary.ExecuteReader();
        if (!rows.Read())
            throw new InvalidDataException("The disk asset facts could not be read.");
        return new(checked((int)rows.GetInt64(0)), checked((int)rows.GetInt64(1)), checked((uint)rows.GetInt64(2)));
    }

    private SqliteCommand Command(string sql) => new(sql, spool.Connection, spool.Write);

    private bool Insert(string sql, object first, object? second = null)
    {
        using var insert = Command(sql);
        insert.Parameters.AddWithValue("$first", first);
        if (second is not null)
            insert.Parameters.AddWithValue("$second", second);
        return insert.ExecuteNonQuery() == 1;
    }
}
