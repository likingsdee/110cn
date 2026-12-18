using Microsoft.Data.Sqlite;
using Serve100.Game;
namespace Serve100.Infrastructure.Storage;
public sealed partial class SqliteStateStore
{
    private static async Task<LocalServiceDeadlines> ReadCharacterServices(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT slot,expires_at FROM local_account_character_services WHERE account='local' ORDER BY slot";
        using var rows=await query.ExecuteReaderAsync(token);var result=LocalServiceDeadlines.Empty;
        while(await rows.ReadAsync(token))result=result.With(checked((byte)rows.GetInt32(0)),rows.GetInt64(1));
        LocalCharacterServiceRules.Validate(result,LocalServiceUsage.Empty);return result;
    }
    private static async Task SaveCharacterServices(SqliteConnection db,SqliteTransaction transaction,LocalServiceDeadlines before,LocalServiceDeadlines next,CancellationToken token)
    {
        for(byte slot=0;slot<8;slot++)
        {
            long previous=before.Get(slot),expiry=next.Get(slot);if(previous==expiry)continue;
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO local_account_character_services(account,slot,expires_at) VALUES('local',$slot,$expiry)
                ON CONFLICT(account,slot) DO UPDATE SET expires_at=excluded.expires_at WHERE expires_at=$before;
                """;
            command.Parameters.AddWithValue("$slot",slot);command.Parameters.AddWithValue("$expiry",expiry);command.Parameters.AddWithValue("$before",previous);
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
    }
}
