using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeOffhandWeaponAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        static string Q(string name)=>"\""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Q(table)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(rows.GetString(2)=="local_weapon_assets")
                throw new InvalidDataException("External weapon foreign keys require an explicit owner migration");
        }
        string ddl=ReplaceQuickSlotConstraint(TableSql(db,tx,"local_weapon_assets"),
            "location=3 AND slot=12","location=3 AND slot IN (12,24)");
        var columns=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="PRAGMA table_info(local_weapon_assets)";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))columns.Add(Q(rows.GetString(1)));
        }
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE (type IN ('view','trigger') OR (type='index' AND tbl_name='local_weapon_assets'))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        foreach(var extra in extras.Where(e=>e.Type is "view" or "trigger"))
            await ExecuteAsync(db,tx,"DROP "+extra.Type+" "+Q(extra.Name)+";",token);
        string fields="rowid,"+string.Join(',',columns);
        await ExecuteAsync(db,tx,"ALTER TABLE local_weapon_assets RENAME TO next_weapon_offhand_v29;"+ddl+";"
            +"INSERT INTO local_weapon_assets("+fields+") SELECT "+fields+" FROM next_weapon_offhand_v29;"
            +"DROP TABLE next_weapon_offhand_v29;",token);
        foreach(var extra in extras.OrderBy(e=>e.Type=="index"?0:e.Type=="view"?1:2))await ExecuteAsync(db,tx,extra.Sql,token);
    }
}
