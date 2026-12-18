using System.Runtime.Versioning;
using System.Security.AccessControl;

namespace Serve100.LegacySqliteImport;

internal sealed class PrivateSqliteOutput : IDisposable
{
    private const UnixFileMode OwnerFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly string destination;
    private readonly ProtectedSqliteWorkspace.PrivateDirectory directory;
    private bool created;
    internal string StagingPath { get; }

    private PrivateSqliteOutput(string destination, ProtectedSqliteWorkspace.PrivateDirectory directory)
    {
        this.destination = destination;
        this.directory = directory;
        StagingPath = Path.Combine(directory.Path, "snapshot.sqlite");
    }

    internal static PrivateSqliteOutput Create(string destination)
    {
        if (new[] { "-wal", "-shm", "-journal" }.Any(suffix => destination.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("The SQLite output path must not name an SQLite sidecar.", nameof(destination));
        RequireNewDestination(destination);
        // A child of the destination directory shares its volume. SQLite
        // journals stay private and publication is a no-replace rename.
        var directory = ProtectedSqliteWorkspace.CreatePrivateDirectory(Path.GetDirectoryName(destination)!,
            ".s9a1-output-", publishing: true);
        return new(destination, directory);
    }

    internal FileStream OpenNewFile()
    {
        const FileOptions options = FileOptions.Asynchronous | FileOptions.SequentialScan;
        var file = OperatingSystem.IsWindows() ? CreateWindowsFile(StagingPath, options) :
            new FileStream(StagingPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                BufferSize = 64 * 1024, Options = options, UnixCreateMode = OwnerFileMode
            });
        created = true;
        return file;
    }

    internal void Publish(CancellationToken token)
    {
        SealedSqliteSnapshot.RejectSidecars(StagingPath);
        if ((File.GetAttributes(StagingPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("The SQLite output staging file must be an ordinary file.");
        if (OperatingSystem.IsWindows())
            VerifyWindowsFile(StagingPath);
        else if (File.GetUnixFileMode(StagingPath) != OwnerFileMode)
            throw new InvalidDataException("The SQLite output staging file is not owner-only.");

        ProtectedSqliteWorkspace.ValidateParent(Path.GetDirectoryName(destination)!, publishing: true);
        RequireNewDestination(destination);
        token.ThrowIfCancellationRequested();
        File.Move(StagingPath, destination, overwrite: false);
        created = false;
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindowsFile(string path, FileOptions options)
    {
        var acl = new FileSecurity();
        ProtectedSqliteWorkspace.SetOwnerOnly(acl, InheritanceFlags.None);
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write,
            FileShare.None, 64 * 1024, options, acl);
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyWindowsFile(string path)
    {
        var acl = new FileInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        if (!ProtectedSqliteWorkspace.HasOwnerOnlyAccess(acl, InheritanceFlags.None))
            throw new InvalidDataException("The Windows SQLite output staging file is not owner-only.");
    }

    private static void RequireNewDestination(string destination)
    {
        if (!Directory.Exists(Path.GetDirectoryName(destination)))
            throw new DirectoryNotFoundException("The SQLite output destination directory must already exist.");
        try { _ = File.GetAttributes(destination); }
        catch (FileNotFoundException)
        {
            SealedSqliteSnapshot.RejectSidecars(destination);
            return;
        }
        throw new IOException("The SQLite output destination already exists.");
    }

    public void Dispose()
    {
        using (directory)
            if (created)
                SealedSqliteSnapshot.DeleteUnpublishedCopy(StagingPath);
    }
}
