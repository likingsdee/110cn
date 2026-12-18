using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeSkillMasterPremiumAsync(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        var attachments=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="SELECT sql FROM sqlite_schema WHERE tbl_name='local_account_premium' AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY type,name";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))attachments.Add(rows.GetString(0));
        }
        await ExecuteAsync(db,transaction,"""
            CREATE TABLE local_account_premium_next (
                account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                premium_type INTEGER NOT NULL CHECK(premium_type IN (22,27)),
                expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 253402300799),
                PRIMARY KEY(account,premium_type));
            INSERT INTO local_account_premium_next SELECT account,premium_type,expires_at FROM local_account_premium;
            DROP TABLE local_account_premium;
            ALTER TABLE local_account_premium_next RENAME TO local_account_premium;
            """,token);
        foreach(string sql in attachments)await ExecuteAsync(db,transaction,sql,token);
    }
}
