using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeCharacterReceiptsAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        // An extension observing the legacy column needs its own migration;
        // never silently move its data source or change its OLD/NEW semantics.
        using(var extensions=db.CreateCommand())
        {
            extensions.Transaction=tx;
            extensions.CommandText="""
                SELECT name FROM sqlite_schema WHERE sql IS NOT NULL AND name NOT GLOB 'sqlite_*'
                  AND ((tbl_name='local_entry_characters' AND type IN ('trigger','index') AND sql LIKE '%receipts_json%')
                    OR (type='view' AND sql LIKE '%local_entry_characters%')) LIMIT 1
                """;
            if(await extensions.ExecuteScalarAsync(token) is string name)
                throw Invalid("character receipt extension requires an explicit migration: "+name);
        }
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT receipts_json FROM local_entry_characters";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();using var json=JsonDocument.Parse(rows.GetString(0));
                if(json.RootElement.ValueKind!=JsonValueKind.Object)throw Invalid("character receipt history is not an object");
            }
        }
        await ExecuteAsync(db,tx,"""
            CREATE TABLE local_character_receipts (
                character_id INTEGER PRIMARY KEY REFERENCES local_entry_characters(id),
                receipts_json TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(receipts_json)));
            INSERT INTO local_character_receipts(character_id,receipts_json)
                SELECT id,receipts_json FROM local_entry_characters;
            """,token);
        using(var verify=db.CreateCommand())
        {
            verify.Transaction=tx;verify.CommandText="""
                SELECT COUNT(*) FROM local_entry_characters c LEFT JOIN local_character_receipts r ON r.character_id=c.id
                WHERE r.character_id IS NULL OR CAST(c.receipts_json AS BLOB)<>CAST(r.receipts_json AS BLOB)
                """;
            if(Convert.ToInt64(await verify.ExecuteScalarAsync(token))!=0)throw Invalid("receipt history copy differs");
        }
        // Preserve the legacy column as an immutable historical copy. New
        // characters receive one row in the same INSERT transaction, including
        // explicit legacy inserts. Runtime writes use local_character_receipts;
        // retaining the old JSON prevents a schema upgrade from silently
        // destroying receipt history.
        await ExecuteAsync(db,tx,"""
            CREATE TRIGGER next_character_receipts_insert AFTER INSERT ON local_entry_characters BEGIN
                INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(NEW.id,NEW.receipts_json);
            END;
            CREATE TRIGGER next_legacy_receipts_update BEFORE UPDATE OF receipts_json ON local_entry_characters
                WHEN NEW.receipts_json<>OLD.receipts_json BEGIN
                SELECT RAISE(ABORT,'receipt history belongs to local_character_receipts');
            END;
            """,token);
    }
}
