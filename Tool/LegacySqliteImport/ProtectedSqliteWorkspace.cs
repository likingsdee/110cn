using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

// The offline executable and its test executable each initialize this once,
// before starting any SQLite work. The native path stays fixed until exit.
internal sealed class ProtectedSqliteWorkspace : IDisposable
{
    private const UnixFileMode OwnerDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    internal const string AnchorFileName = ".workspace-lock";
    private static readonly object Gate = new();
    private static bool initializationStarted;
    private static string? activeRoot;
    private readonly PrivateDirectory scratch;

    internal static string Root => Volatile.Read(ref activeRoot)
        ?? throw new InvalidOperationException("Initialize the protected SQLite workspace before opening a database.");

    private ProtectedSqliteWorkspace(PrivateDirectory scratch) => this.scratch = scratch;

    internal static ProtectedSqliteWorkspace InitializeForProcess()
    {
        lock (Gate)
        {
            if (initializationStarted)
                throw new InvalidOperationException("The SQLite temporary workspace is initialized once per process.");
            initializationStarted = true;
            string defaultParent = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Path.GetTempPath();
            var scratch = CreatePrivateDirectory(Environment.GetEnvironmentVariable("S9A1_IMPORT_SCRATCH_ROOT") ?? defaultParent,
                "s9a1-sqlite-");
            try
            {
                ConfigureNativeDirectory(scratch.Path);
                Volatile.Write(ref activeRoot, scratch.Path);
                return new(scratch);
            }
            catch (Exception error)
            {
                CleanFailedDirectory(scratch, error);
                throw;
            }
        }
    }

    internal static PrivateDirectory CreatePrivateDirectory(string parent, string prefix, bool publishing = false)
    {
        parent = ValidateParent(parent, publishing);
        string path = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
        RequireNewDirectoryPath(path);
        if (OperatingSystem.IsWindows())
            CreateWindowsDirectory(path);
        else
            Directory.CreateDirectory(path, OwnerDirectoryMode);
        FileStream? anchor = null;
        try
        {
            RequireDirectoryHierarchy(path);
            if (OperatingSystem.IsWindows())
                VerifyWindowsDirectory(path);
            else if (File.GetUnixFileMode(path) != OwnerDirectoryMode)
                throw new InvalidDataException("The SQLite scratch directory is not owner-only.");
            if (Directory.EnumerateFileSystemEntries(path).Any())
                throw new InvalidDataException("The SQLite scratch directory must start empty.");

            if (OperatingSystem.IsWindows())
            {
                // A descendant handle without delete sharing prevents
                // ordinary rename/removal of the directory hierarchy.
                anchor = new FileStream(Path.Combine(path, AnchorFileName),
                    FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                ValidateParent(parent, publishing);
                RequireDirectoryHierarchy(path);
                VerifyWindowsDirectory(path);
            }
            return new(path, anchor);
        }
        catch (Exception error)
        {
            CleanFailedDirectory(new(path, anchor), error);
            throw;
        }
    }

    internal static string ValidateParent(string parent, bool publishing = false)
    {
        if (!Path.IsPathFullyQualified(parent))
            throw new ArgumentException("The SQLite scratch parent must be an absolute path.", nameof(parent));
        string absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        RequireDirectoryHierarchy(absolute);
        if (OperatingSystem.IsWindows())
            VerifyWindowsParent(absolute, publishing);
        else
        {
            for (string? directory = absolute; directory is not null; directory = Path.GetDirectoryName(directory))
            {
                UnixFileMode mode = File.GetUnixFileMode(directory);
                if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 &&
                    (!mode.HasFlag(UnixFileMode.StickyBit) || publishing && directory == absolute))
                    throw new InvalidDataException(publishing
                        ? "The SQLite output parent or ancestry allows modification by other users."
                        : "The SQLite scratch ancestry allows directory replacement by other users.");
            }
        }
        return absolute;
    }

    internal static string ReserveSpoolFile()
    {
        string file = Path.Combine(Root, "spool-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var created = new FileStream(file, options);
        return file;
    }

    private static void RequireDirectoryHierarchy(string path)
    {
        for (string? directory = path; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            FileAttributes attributes = File.GetAttributes(directory);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException("The SQLite scratch path must use directories without reparse points.");
        }
    }

    private static void RequireNewDirectoryPath(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("The SQLite scratch directory already exists.");
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyWindowsParent(string directory, bool publishing)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidDataException("Could not identify the SQLite scratch owner.");
        var acl = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        FileSystemRights forbidden = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | (FileSystemRights)0x10000000;
        if (publishing)
            forbidden |= FileSystemRights.Write | (FileSystemRights)0x40000000;
        if (descriptor.DiscretionaryAcl is null || !Trusted(acl.GetOwner(typeof(SecurityIdentifier))) ||
            acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .OfType<FileSystemAccessRule>().Any(rule =>
                    rule.AccessControlType == AccessControlType.Allow &&
                    !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) && !Trusted(rule.IdentityReference) &&
                    (rule.FileSystemRights & forbidden) != 0))
            throw new InvalidDataException(publishing
                ? "The Windows SQLite output parent allows modification by other users."
                : "The Windows SQLite scratch parent allows directory replacement by other users.");

        bool Trusted(IdentityReference? value) => value is SecurityIdentifier sid &&
            (sid.Equals(owner) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindowsDirectory(string directory)
    {
        var acl = new DirectorySecurity();
        SetOwnerOnly(acl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        acl.CreateDirectory(directory);
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyWindowsDirectory(string directory)
    {
        var acl = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        if (!HasOwnerOnlyAccess(acl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit))
            throw new InvalidDataException("The Windows SQLite scratch directory is not owner-only.");
    }

    [SupportedOSPlatform("windows")]
    internal static void SetOwnerOnly(FileSystemSecurity acl, InheritanceFlags inheritance)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidDataException("Could not identify the SQLite workspace owner.");
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
    }

    [SupportedOSPlatform("windows")]
    internal static bool HasOwnerOnlyAccess(FileSystemSecurity acl, InheritanceFlags inheritance)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidDataException("Could not identify the SQLite workspace owner.");
        var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        return acl.AreAccessRulesProtected && owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) &&
            rules.Count == 1 && rules[0] is FileSystemAccessRule rule && owner.Equals(rule.IdentityReference) &&
            !rule.IsInherited && rule.AccessControlType == AccessControlType.Allow &&
            rule.FileSystemRights == FileSystemRights.FullControl && rule.PropagationFlags == PropagationFlags.None &&
            rule.InheritanceFlags == inheritance;
    }

    private static void ConfigureNativeDirectory(string directory)
    {
        // This pragma is deprecated and writes a native process-global.
        // Do it only on the first connection, before any other SQLite call
        // can start. The bundled Windows and Unix VFS honor this directory.
        SqliteWindowsLoader.Register();
        string nativePath = SqliteWindowsLoader.DatabasePath(directory);
        using var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA temp_store_directory='" + nativePath.Replace("'", "''", StringComparison.Ordinal) + "'";
        command.ExecuteNonQuery();
        command.CommandText = "PRAGMA temp_store_directory";
        if (command.ExecuteScalar() is not string actual || !string.Equals(actual, nativePath, StringComparison.Ordinal))
            throw new InvalidDataException("SQLite did not accept the protected native temporary directory.");
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (activeRoot != scratch.Path)
                return;
            Volatile.Write(ref activeRoot, null);
            // No SQLite operation is started after this point. Avoid changing
            // the native process setting again, and never recurse on cleanup.
            scratch.Dispose();
        }
    }

    private static void CleanFailedDirectory(PrivateDirectory directory, Exception primary)
    {
        try { directory.Dispose(); }
        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
        { primary.Data["ScratchCleanup"] = cleanup.GetType().Name; }
    }

    internal sealed class PrivateDirectory(string path, FileStream? anchor) : IDisposable
    {
        internal string Path => path;

        public void Dispose()
        {
            if (anchor is not null)
            {
                anchor.Dispose();
                File.Delete(System.IO.Path.Combine(path, AnchorFileName));
            }
            Directory.Delete(path);
        }
    }
}
