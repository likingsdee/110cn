using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed class SpoolDatabase : IDisposable
{
    private readonly string path;
    internal SqliteConnection Connection { get; }
    internal SqliteTransaction Write { get; }

    private SpoolDatabase(string path, SqliteConnection connection)
    {
        this.path = path;
        Connection = connection;
        using var setup = connection.CreateCommand();
        setup.CommandText = "PRAGMA journal_mode=OFF; PRAGMA cache_size=-2048; PRAGMA temp_store=FILE;";
        setup.ExecuteNonQuery();
        Write = connection.BeginTransaction();
    }

    internal static SpoolDatabase Create()
    {
        string path = ProtectedSqliteWorkspace.ReserveSpoolFile();
        SqliteConnection? db = null;
        try
        {
            db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = SqliteWindowsLoader.DatabasePath(path),
                Mode = SqliteOpenMode.ReadWrite, Pooling = false
            }.ToString());
            db.Open();
            return new(path, db);
        }
        catch
        {
            try { db?.Dispose(); }
            finally { File.Delete(path); }
            throw;
        }
    }

    public void Dispose()
    {
        try { using (Connection) Write.Dispose(); }
        finally { File.Delete(path); }
    }
}
