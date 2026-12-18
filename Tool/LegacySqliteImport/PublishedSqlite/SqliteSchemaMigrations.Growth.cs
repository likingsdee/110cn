using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    // 84 = 成长之契约（90 版 premium.TypeBonusExp）。旧表 CHECK 只允许 22/27/97，
    // 写入成长契约会直接被 SQLite 约束拒绝，整笔开礼包报 AssetsPrepare 作废。
    private const string GrowthPremiumTableSql="""
        CREATE TABLE local_account_premium (
            account TEXT NOT NULL REFERENCES local_entry_accounts(account),
            premium_type INTEGER NOT NULL CHECK(premium_type IN (22,27,84,97)),
            expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 253402300799),
            PRIMARY KEY(account,premium_type))
        """;

    private static async Task UpgradeGrowthPremiumAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        const string table="local_account_premium";
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string name in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Quote(name)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(string.Equals(rows.GetString(2),table,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("External premium foreign keys require an explicit owner migration");
        }
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE (type IN ('view','trigger') OR (type='index' AND tbl_name='local_account_premium'))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        // 保留依赖视图、自定义索引/触发器与物理 rowid；历史复制不重放任何业务触发器。
        foreach(var extra in extras.Where(row=>row.Type is "view" or "trigger"))
            await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        await ExecuteAsync(db,tx,"ALTER TABLE local_account_premium RENAME TO next_growth_premium_v30;"+GrowthPremiumTableSql+";"+"""
            INSERT INTO local_account_premium(rowid,account,premium_type,expires_at)
                SELECT rowid,account,premium_type,expires_at FROM next_growth_premium_v30;
            DROP TABLE next_growth_premium_v30;
            """,token);
        foreach(var extra in extras.OrderBy(row=>row.Type=="index"?0:row.Type=="view"?1:2))
            await ExecuteAsync(db,tx,extra.Sql,token);
    }
}
