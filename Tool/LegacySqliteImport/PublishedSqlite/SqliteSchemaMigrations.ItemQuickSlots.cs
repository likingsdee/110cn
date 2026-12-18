using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeItemQuickSlotsAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        string[] targets=["local_weapon_assets","local_fate_exchange_purchases"];
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        // Rebuilding a referenced parent needs an explicit migration of that owner.
        // Reject before dropping anything rather than allowing RENAME to retarget its FK.
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Quote(table)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(targets.Contains(rows.GetString(2),StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("External quick-slot asset or receipt foreign keys require an explicit owner migration");
        }
        var definitions=new List<(string Name,string Sql,string Columns)>();
        foreach(string table in targets)
        {
            string ddl=TableSql(db,tx,table);
            if(table=="local_weapon_assets")
                ddl=ReplaceQuickSlotConstraint(ddl,"location=0 AND slot BETWEEN 9 AND 64","location=0 AND slot BETWEEN 3 AND 64");
            else
                ddl=ReplaceQuickSlotConstraint(ddl,"json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 65 AND 120",
                    "(json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 3 AND 8 OR json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 65 AND 120)");
            var columns=new List<string>();
            using(var read=db.CreateCommand())
            {
                read.Transaction=tx;read.CommandText="PRAGMA table_info("+Quote(table)+")";
                using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))columns.Add(Quote(rows.GetString(1)));
            }
            definitions.Add((table,ddl,"rowid,"+string.Join(',',columns)));
        }
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE (type IN ('view','trigger') OR
                    (type='index' AND tbl_name IN ('local_weapon_assets','local_fate_exchange_purchases')))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        // Remove the complete dependency graph before either RENAME. Copying historical
        // rows must not fire custom business/audit triggers or immutable-ledger guards.
        foreach(var extra in extras.Where(row=>row.Type is "view" or "trigger"))
            await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        foreach(var table in definitions)
        {
            string prior="next_quickslots_v24_"+table.Name;
            await ExecuteAsync(db,tx,"ALTER TABLE "+Quote(table.Name)+" RENAME TO "+Quote(prior)+";"+table.Sql+";",token);
            await ExecuteAsync(db,tx,"INSERT INTO "+Quote(table.Name)+"("+table.Columns+") SELECT "+table.Columns+" FROM "+Quote(prior)+
                ";DROP TABLE "+Quote(prior)+";",token);
        }
        foreach(var extra in extras.OrderBy(row=>row.Type=="index"?0:row.Type=="view"?1:2))
            await ExecuteAsync(db,tx,extra.Sql,token);
    }

    private static string ReplaceQuickSlotConstraint(string sql,string prior,string next)
    {
        // The catalog accepts whitespace, keyword case and comments. Match the same
        // published tokens while leaving quoted JSON paths and every other clause intact.
        const string trivia=@"(?:\s|/\*[\s\S]*?\*/|--[^\r\n]*(?:\r?\n|$))*";
        var tokens=NormalizeDefinition(prior).Split('\u001f',StringSplitOptions.RemoveEmptyEntries);
        var pattern=new Regex(string.Join(trivia,tokens.Select(Regex.Escape)),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var matches=pattern.Matches(sql);
        if(matches.Count!=1)throw new InvalidDataException("Quick-slot constraint differs from its published schema");
        var match=matches[0];return sql[..match.Index]+next+sql[(match.Index+match.Length)..];
    }
}
