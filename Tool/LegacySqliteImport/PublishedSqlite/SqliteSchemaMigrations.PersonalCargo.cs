using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradePersonalCargoAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        // Retain the historical constrained column. Rebuilding the character parent table
        // would invalidate unrelated FK owners; the new column takes over without changing IDs.
        await ExecuteAsync(db,tx,"""
            ALTER TABLE local_entry_characters ADD COLUMN personal_capacity_100 INTEGER NOT NULL DEFAULT 152
                CHECK(personal_capacity_100 BETWEEN 0 AND 264);
            UPDATE local_entry_characters SET personal_capacity_100=personal_capacity;
            """,token);
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' AND name<>'local_weapon_assets'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"")+"\"";
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Quote(table)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(string.Equals(rows.GetString(2),"local_weapon_assets",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("External weapon foreign keys require an explicit personal-cargo migration");
        }
        string ddl;
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT sql FROM sqlite_schema WHERE type='table' AND name='local_weapon_assets'";
            ddl=(string?)await read.ExecuteScalarAsync(token)??throw new InvalidDataException("Personal-cargo weapon table is absent");
        }
        const string oldRange="location=2 AND slot BETWEEN 0 AND 151";
        if(!ddl.Contains(oldRange,StringComparison.Ordinal)||ddl.IndexOf(oldRange,StringComparison.Ordinal)!=ddl.LastIndexOf(oldRange,StringComparison.Ordinal))
            throw new InvalidDataException("Personal-cargo weapon range differs from its published schema");
        string widened=ddl.Replace(oldRange,"location=2 AND slot BETWEEN 0 AND 263",StringComparison.Ordinal);
        var columns=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="PRAGMA table_info(local_weapon_assets)";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))columns.Add(Quote(rows.GetString(1)));
        }
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE ((tbl_name='local_weapon_assets' AND type IN ('trigger','index'))
                    OR type IN ('view','trigger'))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        // Keep views valid during ALTER TABLE's dependency validation. Their original SQL
        // is restored after the old table is dropped, including callers of these views.
        await ExecuteAsync(db,tx,"ALTER TABLE local_weapon_assets RENAME TO next_weapon_assets_v13;"+widened+";",token);
        string columnList="rowid,"+string.Join(',',columns);
        await ExecuteAsync(db,tx,"INSERT INTO local_weapon_assets("+columnList+") SELECT "+columnList+
            " FROM next_weapon_assets_v13; DROP TABLE next_weapon_assets_v13;",token);
        // Dropping a view also drops its INSTEAD OF triggers. Preserve the full view/trigger
        // graph, including indirect callers whose SQL does not mention the weapon table.
        foreach(var extra in extras)await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        foreach(var extra in extras.OrderBy(x=>x.Type=="view"?0:x.Type=="index"?1:2))
            await ExecuteAsync(db,tx,extra.Sql,token);
    }
}
