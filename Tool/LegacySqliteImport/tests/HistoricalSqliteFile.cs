using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal sealed class HistoricalSqliteFile : IDisposable
{
    private readonly string path=Path.Combine(ProtectedSqliteWorkspace.Root,"historical-"+Guid.NewGuid().ToString("N")+".db");

    public SqliteConnection Open()
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=SqliteWindowsLoader.DatabasePath(path),
            ForeignKeys=true,
            Pooling=false
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()=>File.Delete(path);
}
