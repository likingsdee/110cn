using System.Text;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record SourceModulePlan(string Name, int Version);
internal sealed record SourceTablePlan(string Name, long Rows, string Sha256);
internal sealed record LocalEntrySourcePlan(long CharacterIdHighWater, long MaxCharacterId, long PetSerialNext,
    uint MaxCurrentPetSerial, int AssetUidCount, int SharedPositionCount);
internal sealed record SourceSnapshotPlan(int FormatVersion, string SourceSha256, long SourceBytes, string SourceEncoding,
    IReadOnlyList<SourceModulePlan> Modules, IReadOnlyList<SourceTablePlan> Tables, LocalEntrySourcePlan? LocalEntry);

internal static class SourceSnapshotPlanner
{
    internal static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static Task<SourceSnapshotPlan> BuildAsync(string snapshotPath, string expectedSha256, CancellationToken token) =>
        BuildAsync(snapshotPath, expectedSha256, null, null, token);

    internal static async Task<FoundationSource> ReadFoundationAsync(string snapshotPath, string expectedSha256, CancellationToken token)
    {
        var capture = new FoundationCapture();
        var plan = await BuildAsync(snapshotPath, expectedSha256, capture, null, token);
        return new(plan, capture.Rows);
    }

    internal static async Task<SnapshotImportSource> ReadSnapshotAsync(string snapshotPath, string expectedSha256, CancellationToken token)
    {
        var capture = new SnapshotCapture();
        var plan = await BuildAsync(snapshotPath, expectedSha256, null, capture, token);
        return new(plan, capture.Tables, capture.AssetIds, capture.SharedPositions);
    }

    private static async Task<SourceSnapshotPlan> BuildAsync(string snapshotPath, string expectedSha256,
        FoundationCapture? capture, SnapshotCapture? snapshot, CancellationToken token)
    {
        using var seal = await SealedSqliteSnapshot.OpenAsync(snapshotPath, expectedSha256, token);
        return await BuildAsync(seal, capture, snapshot, token);
    }

    internal static Task<SourceSnapshotPlan> ReadFoundationIntoAsync(SealedSqliteSnapshot seal,
        IFoundationCapture capture, CancellationToken token) => BuildAsync(seal, capture, null, token);

    internal static Task<SourceSnapshotPlan> ReadSnapshotIntoAsync(SealedSqliteSnapshot seal,
        ISnapshotCapture capture, CancellationToken token) => BuildAsync(seal, null, capture, token, allowFoundationOnly: true);

    private static async Task<SourceSnapshotPlan> BuildAsync(SealedSqliteSnapshot seal,
        IFoundationCapture? capture, ISnapshotCapture? snapshot, CancellationToken token, bool allowFoundationOnly = false)
    {
        SourceSnapshotPlan plan;
        using (var db = await seal.OpenReadOnlyAsync(token))
        {
            using var read = db.BeginTransaction(deferred: true);
            RequireIntegrity(db, read, token);
            var (modules, tables) = SqliteSchemaMigrations.InspectSealedSnapshot(db, read);
            if (capture is not null)
            {
                if (modules.Count != 1 || modules[0] != ("foundation", 1))
                    throw new InvalidDataException("The Foundation import requires a Foundation-only source snapshot.");
                capture.CheckSize(db, read);
            }
            if (snapshot is not null && modules.Count == 1 && !allowFoundationOnly)
                throw new InvalidDataException("Use the Foundation rehearsal for a Foundation-only source snapshot.");
            string encodingName = GetEncodingName(db, read);
            var fields = new SourceFieldMap(SourceEncoding(encodingName), capture, snapshot);
            var summaries = new List<SourceTablePlan>();
            foreach (string table in tables)
                summaries.Add(fields.Scan(db, read, table, token));
            var local = modules.Any(module => module.Name == "local-entry")
                ? fields.FinishLocalEntry(db, read)
                : null;
            plan = new(1, seal.Sha256, seal.Size, encodingName,
                modules.Select(module => new SourceModulePlan(module.Name, module.Version)).ToArray(), summaries, local);
            token.ThrowIfCancellationRequested();
            read.Commit();
        }

        await seal.VerifyAsync(token);
        return plan;
    }

    private static string GetEncodingName(SqliteConnection db, SqliteTransaction read)
    {
        using var query = db.CreateCommand();
        query.Transaction = read;
        query.CommandText = "PRAGMA encoding";
        return query.ExecuteScalar() as string ?? throw new InvalidDataException("SQLite encoding is absent.");
    }

    private static Encoding SourceEncoding(string name) => name switch
    {
        "UTF-8" => StrictUtf8,
        "UTF-16le" => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
        "UTF-16be" => new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true),
        _ => throw new InvalidDataException("Unsupported SQLite source encoding.")
    };

    internal static void RequireIntegrity(SqliteConnection db, SqliteTransaction read, CancellationToken token)
    {
        using var query = db.CreateCommand();
        query.Transaction = read;
        query.CommandText = "PRAGMA integrity_check";
        using var rows = query.ExecuteReader();
        if (!rows.Read() || rows.GetString(0) != "ok" || rows.Read())
            throw new InvalidDataException("SQLite snapshot failed integrity_check.");
        token.ThrowIfCancellationRequested();
    }
}
