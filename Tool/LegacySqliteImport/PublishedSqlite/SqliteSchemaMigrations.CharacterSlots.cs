using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeCharacterSlotsAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        const string table="local_entry_characters",backup="next_character_slots_v28";
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
        string ddl=ReplaceQuickSlotConstraint(TableSql(db,tx,table),"storage_slot BETWEEN 0 AND 31","storage_slot BETWEEN 0 AND 99");
        // Recreate under the SAME name: RENAME would rewrite every child FK and view.
        // Reject cascading/custom delete actions before dropping the parent. NO ACTION
        // references are deferred until the identical parent identities are restored.
        var tables=new List<string>();var extras=new List<string>();
        using(var query=db.CreateCommand())
        {
            query.Transaction=tx;query.CommandText="SELECT name FROM sqlite_schema WHERE type='table'";
            using var rows=await query.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string child in tables)
        {
            using var query=db.CreateCommand();query.Transaction=tx;query.CommandText="PRAGMA foreign_key_list("+Quote(child)+")";
            using var rows=await query.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
                if(string.Equals(rows.GetString(2),table,StringComparison.OrdinalIgnoreCase)&&rows.GetString(6)!="NO ACTION")
                    throw new InvalidDataException("Character capacity migration cannot execute external delete actions");
        }
        using(var query=db.CreateCommand())
        {
            query.Transaction=tx;query.CommandText="SELECT sql FROM sqlite_schema WHERE tbl_name=$table AND type IN ('index','trigger') AND sql IS NOT NULL ORDER BY type,name";
            query.Parameters.AddWithValue("$table",table);
            using var rows=await query.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))extras.Add(rows.GetString(0));
        }
        long sequence;
        using(var query=db.CreateCommand())
        {
            query.Transaction=tx;query.CommandText="SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name='local_entry_characters'),0)";
            sequence=Convert.ToInt64(await query.ExecuteScalarAsync(token),System.Globalization.CultureInfo.InvariantCulture);
        }
        await ExecuteAsync(db,tx,"PRAGMA defer_foreign_keys=ON;"+
            "CREATE TEMP TABLE "+backup+" AS SELECT * FROM "+table+";DROP TABLE "+table+";"+ddl+";"+
            "INSERT INTO "+table+" SELECT * FROM "+backup+";DROP TABLE "+backup+";",token);
        using(var restore=db.CreateCommand())
        {
            restore.Transaction=tx;restore.CommandText="""
                UPDATE sqlite_sequence SET seq=MAX(seq,$seq) WHERE name='local_entry_characters';
                INSERT INTO sqlite_sequence(name,seq) SELECT 'local_entry_characters',$seq
                    WHERE NOT EXISTS(SELECT 1 FROM sqlite_sequence WHERE name='local_entry_characters');
                """;
            restore.Parameters.AddWithValue("$seq",sequence);await restore.ExecuteNonQueryAsync(token);
        }
        foreach(string extra in extras)await ExecuteAsync(db,tx,extra,token);
        await ExecuteAsync(db,tx,"ALTER TABLE local_entry_accounts ADD COLUMN character_slot_expansion INTEGER NOT NULL DEFAULT 0 CHECK(character_slot_expansion BETWEEN 0 AND 68);",token);
        using var check=db.CreateCommand();check.Transaction=tx;check.CommandText="PRAGMA foreign_key_check";
        using var violations=await check.ExecuteReaderAsync(token);
        if(await violations.ReadAsync(token))throw new InvalidDataException("Character capacity migration changed foreign-key ownership");
    }
}
