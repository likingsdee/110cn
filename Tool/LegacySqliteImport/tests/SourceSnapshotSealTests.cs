using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

internal static class SourceSnapshotSealTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("SQLite seal captures committed WAL pages and excludes uncommitted writes", IncludesCommittedWalAsync);
        yield return ("SQLite seal reads the committed rollback-journal snapshot", CapturesRollbackJournalAsync);
        if (OperatingSystem.IsWindows())
            yield return ("SQLite seal preserves committed facts at Windows sidecar boundaries 251-260", WindowsPathBoundariesAsync);
        yield return ("SQLite seal refuses unsafe paths, corrupt files and foreign key violations", RejectsUnsafeInputAsync);
        yield return ("SQLite seal and upgrade reject writable or reparse output ancestry", RejectsUnsafeOutputParentsAsync);
    }

    private static Task IncludesCommittedWalAsync() => IncludesCommittedWalAsync(null);

    private static async Task IncludesCommittedWalAsync(int? sourcePathLength)
    {
        using var files = await Fixture.CreateAsync(foundationOnly: true, sourcePathLength: sourcePathLength);
        Check(sourcePathLength is null || files.Path.Length == sourcePathLength, "The WAL source path length differs");
        string destination = OutputPath(files, sourcePathLength);
        using var writer = Open(files.Path, SqliteOpenMode.ReadWrite);
        Check((string?)Sql(writer, "PRAGMA journal_mode=WAL") == "wal", "WAL fixture was not enabled");
        Sql(writer, "PRAGMA wal_autocheckpoint=0");
        Sql(writer, "INSERT INTO foundation_state VALUES('record','old main')");
        Sql(writer, "PRAGMA wal_checkpoint(TRUNCATE)");
        Sql(writer, """
            UPDATE foundation_state SET value='committed WAL' WHERE key='record';
            INSERT INTO foundation_state VALUES('雪','峰');
            """);
        Check(new FileInfo(files.Path + "-wal").Length > 32, "The fixture has no committed WAL frames");
        using (var mainOnly = Open(SealedSqliteSnapshot.ImmutableDataSource(files.Path), SqliteOpenMode.ReadOnly, uri: true))
            Check((string?)Sql(mainOnly, "SELECT value FROM foundation_state WHERE key='record'") == "old main",
                "The WAL fixture already checkpointed its committed update");

        using var uncommitted = writer.BeginTransaction();
        Sql(writer, "UPDATE foundation_state SET value='uncommitted'; INSERT INTO foundation_state VALUES('pending','hidden')",
            uncommitted);
        string mainBefore = Hash(files.Path), walBefore = Hash(files.Path + "-wal");
        var report = await SourceSnapshotSeal.SealAsync(files.Path, destination, default);
        Check(Hash(files.Path) == mainBefore && Hash(files.Path + "-wal") == walBefore, "Sealing modified SQLite source data");
        Check(report.SnapshotPath == destination && report.SourceBytes == new FileInfo(destination).Length &&
            report.SourceSha256 == Hash(destination), "Report differs from the sealed bytes");
        CheckPrivateFile(destination);
        using (var copy = Open(destination, SqliteOpenMode.ReadOnly))
        {
            Check((string?)Sql(copy, "PRAGMA journal_mode") == "delete", "The sealed copy retained WAL journal mode");
            Check((string?)Sql(copy, "SELECT value FROM foundation_state WHERE key='record'") == "committed WAL",
                "The sealed copy missed the committed WAL update");
            Check((string?)Sql(copy, "SELECT value FROM foundation_state WHERE key='雪'") == "峰",
                "The sealed copy missed a committed WAL insert");
            Check((long?)Sql(copy, "SELECT COUNT(*) FROM foundation_state") == 2, "The sealed copy exposed an uncommitted row");
        }
        var plan = await SourceSnapshotPlanner.BuildAsync(destination, report.SourceSha256, default);
        Check(plan.Tables.Single().Rows == 2, "Plan could not verify the sealed WAL result");
        CheckOnlyPaths(files, destination, files.Path + "-wal", files.Path + "-shm");
    }

    private static Task CapturesRollbackJournalAsync() => CapturesRollbackJournalAsync(null);

    private static async Task CapturesRollbackJournalAsync(int? sourcePathLength)
    {
        using var files = await Fixture.CreateAsync(foundationOnly: true, sourcePathLength: sourcePathLength);
        Check(sourcePathLength is null || files.Path.Length == sourcePathLength, "The rollback source path length differs");
        string destination = OutputPath(files, sourcePathLength);
        using var writer = Open(files.Path, SqliteOpenMode.ReadWrite);
        Check((string?)Sql(writer, "PRAGMA journal_mode=DELETE") == "delete", "Rollback fixture has the wrong mode");
        Sql(writer, "INSERT INTO foundation_state VALUES('record','committed')");
        using var uncommitted = writer.BeginTransaction();
        Sql(writer, "UPDATE foundation_state SET value='pending'", uncommitted);
        Check(File.Exists(files.Path + "-journal"), "The fixture has no rollback journal");
        string original = Hash(files.Path), journal = Hash(files.Path + "-journal");
        var report = await SourceSnapshotSeal.SealAsync(files.Path, destination, default);
        Check(Hash(files.Path) == original && Hash(files.Path + "-journal") == journal, "Sealing changed the rollback source");
        using var copy = Open(destination, SqliteOpenMode.ReadOnly);
        Check((string?)Sql(copy, "SELECT value FROM foundation_state") == "committed", "Backup read an uncommitted change");
        Check(report.SourceSha256 == Hash(destination), "The rollback seal digest differs");
        CheckPrivateFile(destination);
        CheckOnlyPaths(files, destination, files.Path + "-journal");
    }

    private static async Task WindowsPathBoundariesAsync()
    {
        foreach (int length in Enumerable.Range(251, 10))
        {
            await IncludesCommittedWalAsync(length);
            await CapturesRollbackJournalAsync(length);
        }
    }

    private static async Task RejectsUnsafeOutputParentsAsync()
    {
        using var sealedSource = await Fixture.CreateAsync(foundationOnly: true);
        using var legacySource = await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(31, marked: true);
        string legacySha = Hash(legacySource.Source);
        string root = Path.GetDirectoryName(sealedSource.Path)!;
        string writable = Path.Combine(root, "untrusted 雪 output");
        string regular = Path.Combine(root, "normal output");
        string junction = Path.Combine(root, "junction");
        Directory.CreateDirectory(writable);
        Directory.CreateDirectory(regular);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                AllowOtherFiles(writable);
                await ProtectedSqliteWorkspaceTests.MakeWindowsJunctionAsync(junction, regular);
            }
            else
            {
                File.SetUnixFileMode(writable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.OtherWrite | UnixFileMode.StickyBit);
                Directory.CreateSymbolicLink(junction, regular);
            }
            foreach (var (parent, reason) in new[] { (writable, "other users"), (junction, "reparse") })
            {
                await RejectAsync<InvalidDataException>(sealedSource.Path, Path.Combine(parent, "seal.sqlite"), reason);
                await RejectUpgradeAsync(Path.Combine(parent, "upgrade.sqlite"), reason);
            }
            Check(!Directory.EnumerateFileSystemEntries(writable).Any() && !Directory.EnumerateFileSystemEntries(regular).Any(),
                "A refused output left an artifact");
            Check(Hash(legacySource.Source) == legacySha, "A refused upgrade changed its source");
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            foreach (string directory in new[] { writable, regular })
            {
                File.Delete(Path.Combine(directory, "seal.sqlite"));
                File.Delete(Path.Combine(directory, "upgrade.sqlite"));
                Directory.Delete(directory);
            }
        }

        async Task RejectUpgradeAsync(string output, string reason)
        {
            try { await SourceWorkCopyUpgrade.UpgradeAsync(legacySource.Source, legacySha, output, default); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
            throw new InvalidOperationException($"Expected upgrade output rejection containing {reason}");
        }
    }

    internal static void CheckPrivateFile(string path)
    {
        if (OperatingSystem.IsWindows())
            CheckPrivateWindowsFile(path);
        else
            Check(File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "Published Unix mode differs from 0600");
    }

    [SupportedOSPlatform("windows")]
    private static void CheckPrivateWindowsFile(string path)
    {
        using var user = WindowsIdentity.GetCurrent();
        var owner = user.User;
        var acl = new FileInfo(path).GetAccessControl();
        var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        Check(owner is not null && acl.AreAccessRulesProtected && owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) &&
            rules.Count == 1 && rules[0] is FileSystemAccessRule rule && owner.Equals(rule.IdentityReference) &&
            rule.AccessControlType == AccessControlType.Allow && rule.FileSystemRights == FileSystemRights.FullControl && !rule.IsInherited,
            "Published Windows output ACL is not protected and owner-only");
    }

    [SupportedOSPlatform("windows")]
    private static void AllowOtherFiles(string path)
    {
        var directory = new DirectoryInfo(path);
        var acl = directory.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.CreateFiles, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    private static async Task RejectsUnsafeInputAsync()
    {
        using var files = await Fixture.CreateAsync(foundationOnly: true);
        string destination = OutputPath(files), initial = Hash(files.Path);
        await RejectAsync<ArgumentException>("relative.db", destination, "absolute");
        await RejectAsync<ArgumentException>(files.Path, "relative.db", "absolute");
        await RejectAsync<ArgumentException>(files.Path, files.Path + "-wal", "sidecar");
        await RejectAsync<IOException>(files.Path, files.Path, "already exists");
        await RejectAsync<DirectoryNotFoundException>(files.Path, Path.Combine(Path.GetDirectoryName(destination)!, "missing", "copy.db"), "directory");
        File.WriteAllText(destination, "existing");
        await RejectAsync<IOException>(files.Path, destination, "already exists");
        Check(File.ReadAllText(destination) == "existing", "Existing output was replaced");
        File.Delete(destination);
        foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
        {
            File.WriteAllText(destination + suffix, "existing sidecar");
            await RejectAsync<InvalidDataException>(files.Path, destination, "sidecar");
            Check(File.ReadAllText(destination + suffix) == "existing sidecar", "Existing sidecar was replaced");
            File.Delete(destination + suffix);
        }
        Check(Hash(files.Path) == initial, "A path refusal changed the input");

        string corrupt = Path.Combine(Path.GetDirectoryName(files.Path)!, "corrupt.db");
        File.WriteAllBytes(corrupt, new byte[512]);
        try { await RejectAsync<SqliteException>(corrupt, destination, "not a database"); }
        finally { File.Delete(corrupt); }

        using (var corruptForeignKeys = Open(files.Path, SqliteOpenMode.ReadWrite, foreignKeys: false))
            Sql(corruptForeignKeys, """
                CREATE TABLE parents(id INTEGER PRIMARY KEY);
                CREATE TABLE children(id INTEGER PRIMARY KEY REFERENCES parents(id));
                INSERT INTO children VALUES(7);
                """);
        string invalid = Hash(files.Path);
        await RejectAsync<InvalidDataException>(files.Path, destination, "foreign_key_check");
        Check(Hash(files.Path) == invalid, "Foreign key refusal changed the input");
        CheckOnlyPaths(files);
    }

    private static async Task RejectAsync<T>(string source, string destination, string reason) where T : Exception
    {
        try { await SourceSnapshotSeal.SealAsync(source, destination, default); }
        catch (T error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} containing {reason}");
    }

    private static string OutputPath(Fixture files, int? length = null)
    {
        string directory = Path.GetDirectoryName(files.Path)!;
        const string name = "snapshot 雪 #.db";
        string path = Path.Combine(directory, name);
        return length is int exact ? Path.Combine(directory, new string('y', exact - path.Length) + name) : path;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode, bool uri = false, bool foreignKeys = true)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = uri ? path : SqliteWindowsLoader.DatabasePath(path),
            Mode = mode, Pooling = false, ForeignKeys = foreignKeys
        }.ToString());
        db.Open();
        return db;
    }

    private static object? Sql(SqliteConnection db, string sql, SqliteTransaction? transaction = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void CheckOnlyPaths(Fixture files, params string[] others) =>
        Check(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(files.Path)!).ToHashSet(StringComparer.Ordinal)
            .SetEquals(others.Append(files.Path)), "Sealing left an unexpected file or sidecar");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
