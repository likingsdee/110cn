using Microsoft.Data.Sqlite;
namespace Serve100.Infrastructure.Storage;
internal static partial class SqliteSchemaMigrations
{
    private static Task UpgradeCharacterServicesAsync(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
        =>ExecuteAsync(db,transaction,"""
            CREATE TABLE local_account_character_services (
                account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 7),
                expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 4294967295),
                PRIMARY KEY(account,slot));
            """,token);
}
