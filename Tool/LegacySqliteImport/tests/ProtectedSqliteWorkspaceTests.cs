using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

internal static class ProtectedSqliteWorkspaceTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("SQLite workspace protects its root and native FILE spills", ProtectsNativeSpillAsync);
        yield return ("SQLite workspace keeps concurrent spools distinct and cleans success or failure", ConcurrentSpoolsAsync);
        yield return ("SQLite workspace rejects reparse ancestors and repeat native initialization", RejectsUnsafeParentsAsync);
    }

    private static Task ProtectsNativeSpillAsync()
    {
        string root = ProtectedSqliteWorkspace.Root;
        if (OperatingSystem.IsWindows())
        {
            CheckWindowsAcl(root);
            CheckWindowsAnchor(root);
        }
        else
            Check(File.GetUnixFileMode(root) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute),
                "Unix scratch directory permissions differ");

        using (var db = new SqliteConnection("Data Source=:memory:;Pooling=False"))
        {
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = "PRAGMA temp_store_directory";
            Check((string?)query.ExecuteScalar() == SqliteWindowsLoader.DatabasePath(root), "Native SQLite temp root differs");
            query.CommandText = """
                PRAGMA temp_store=FILE;
                CREATE TEMP TABLE spill(bytes BLOB);
                PRAGMA temp.cache_size=2;
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<64)
                    INSERT INTO spill SELECT zeroblob(32768) FROM n;
                """;
            query.ExecuteNonQuery();
            query.CommandText = "SELECT SUM(length(bytes)) FROM spill";
            Check((long?)query.ExecuteScalar() == 2L * 1024 * 1024, "The SQLite temp fixture did not write its data");
            if (OperatingSystem.IsWindows())
                Check(WorkspaceDataEntries().Any(), "No native SQLite FILE spill appeared inside the protected Windows directory");
            else if (OperatingSystem.IsLinux() && Directory.Exists("/proc/self/fd"))
                Check(Directory.EnumerateFiles("/proc/self/fd").Any(file =>
                    new FileInfo(file).LinkTarget?.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true),
                    "No native SQLite spill descriptor points into the protected directory");
        }
        Check(!WorkspaceDataEntries().Any(), "Native SQLite spill remained after closing its connection");
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static void CheckWindowsAnchor(string root)
    {
        string parent = Path.GetDirectoryName(root)!;
        string renamed = Path.GetFullPath(Path.Combine(parent, Path.GetFileName(root) + "-rename-probe"));
        Check(Path.GetDirectoryName(renamed) == parent && File.Exists(Path.Combine(root, ProtectedSqliteWorkspace.AnchorFileName)),
            "The synthetic anchor probe is not inside the workspace parent");
        bool blocked = false, moved = false;
        try
        {
            Directory.Move(root, renamed);
            moved = true;
        }
        catch (IOException) { blocked = true; }
        finally { if (moved) Directory.Move(renamed, root); }
        Check(blocked, "Windows allowed renaming the SQLite scratch directory with the anchor held");
    }

    [SupportedOSPlatform("windows")]
    private static void CheckWindowsAcl(string root)
    {
        using var current = WindowsIdentity.GetCurrent();
        var owner = current.User;
        var acl = new DirectoryInfo(root).GetAccessControl();
        var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        Check(owner is not null && acl.AreAccessRulesProtected && owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) &&
            rules.Count == 1 && rules[0] is FileSystemAccessRule rule &&
            owner.Equals(rule.IdentityReference) && rule.AccessControlType == AccessControlType.Allow &&
            rule.FileSystemRights == FileSystemRights.FullControl && !rule.IsInherited &&
            rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit),
            "Windows scratch ACL is not owner-only");
    }

    private static async Task ConcurrentSpoolsAsync()
    {
        using var open = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        Task success = Task.Run(() => WriteSpool(fail: false));
        Task failed = Task.Run(() => WriteSpool(fail: true));
        try
        {
            Check(open.Wait(TimeSpan.FromSeconds(20)), "Concurrent spool fixtures did not reach their barrier");
            string[] files = WorkspaceDataEntries().ToArray();
            Check(files.Length == 2 && files[0] != files[1], "Spools did not use distinct private workspace files");
        }
        finally
        {
            release.Set();
            await Task.WhenAll(success, failed);
        }
        Check(!WorkspaceDataEntries().Any(), "Spool files survived cleanup");

        void WriteSpool(bool fail)
        {
            try
            {
                using var spool = SpoolDatabase.Create();
                using var command = spool.Connection.CreateCommand();
                command.Transaction = spool.Write;
                command.CommandText = "CREATE TABLE sample(value BLOB); INSERT INTO sample VALUES(X'00FF')";
                command.ExecuteNonQuery();
                open.Signal();
                Check(release.Wait(TimeSpan.FromSeconds(20)), "Concurrent spool fixture was not released");
                if (fail)
                    throw new InvalidOperationException("synthetic spool failure");
                spool.Write.Commit();
            }
            catch (InvalidOperationException error) when (error.Message == "synthetic spool failure") { }
        }
    }

    private static async Task RejectsUnsafeParentsAsync()
    {
        Reject<ArgumentException>(() => ProtectedSqliteWorkspace.ValidateParent("relative"));
        Reject<InvalidOperationException>(() => ProtectedSqliteWorkspace.InitializeForProcess());
        string root = ProtectedSqliteWorkspace.Root;
        string unsafeParent = Path.Combine(root, "unsafe parent");
        Directory.CreateDirectory(unsafeParent);
        try
        {
            if (OperatingSystem.IsWindows())
                GiveWindowsDeleteChild(unsafeParent);
            else
                File.SetUnixFileMode(unsafeParent, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
            Reject<InvalidDataException>(() => ProtectedSqliteWorkspace.ValidateParent(unsafeParent));
        }
        finally { Directory.Delete(unsafeParent); }
        string target = Path.Combine(root, "真实 target");
        string child = Path.Combine(target, "child");
        string link = Path.Combine(root, "link junction");
        Directory.CreateDirectory(child);
        try
        {
            if (OperatingSystem.IsWindows())
                await MakeWindowsJunctionAsync(link, target);
            else
                Directory.CreateSymbolicLink(link, target);
            Reject<InvalidDataException>(() => ProtectedSqliteWorkspace.ValidateParent(Path.Combine(link, "child")));
            Check(!Directory.EnumerateFileSystemEntries(child).Any(), "Rejected scratch path modified its target");
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(child);
            Directory.Delete(target);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void GiveWindowsDeleteChild(string path)
    {
        var directory = new DirectoryInfo(path);
        var acl = directory.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    [SupportedOSPlatform("windows")]
    internal static async Task MakeWindowsJunctionAsync(string path, string target)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add($"New-Item -ItemType Junction -Path '{Escape(path)}' -Target '{Escape(target)}' -ErrorAction Stop | Out-Null");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not create the synthetic junction");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await process.WaitForExitAsync(timeout.Token);
        Check(process.ExitCode == 0, "Could not create the synthetic junction");

        static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
    }

    private static void Reject<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static IEnumerable<string> WorkspaceDataEntries() =>
        Directory.EnumerateFileSystemEntries(ProtectedSqliteWorkspace.Root)
            .Where(path => Path.GetFileName(path) != ProtectedSqliteWorkspace.AnchorFileName);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
