using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeCommonInventoryAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE ((tbl_name='local_item_assets' AND type IN ('trigger','index'))
                    OR (type IN ('view','trigger') AND sql LIKE '%local_item_assets%'))
                    AND name NOT GLOB 'sqlite_*'
                    AND name NOT IN ('next_item_account_cargo','next_item_fate_collection') ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' AND name<>'local_item_assets'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="PRAGMA foreign_key_list(\""+table.Replace("\"","\"\"")+"\")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(string.Equals(rows.GetString(2),"local_item_assets",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("External item foreign keys require an explicit owner migration");
        }
        // This is a new v10 step on the target repository's v9 schema. Earlier DDL stays immutable;
        // all existing rows and rowids are copied while only the supported account containers widen.
        await ExecuteAsync(db,tx,"""
            ALTER TABLE local_item_assets RENAME TO next_item_assets_v8;
            CREATE TABLE local_item_assets (
                account TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account),
                character_id INTEGER NULL REFERENCES local_entry_characters(id),
                instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                    AND instance_id<>'00000000000000000000000000000000'),
                template_json TEXT NOT NULL CHECK(json_valid(template_json)),
                count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295),
                location INTEGER NOT NULL CHECK(location IN (0,2,3,12,44,45,255)),
                slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 65535),
                attributes_json TEXT NOT NULL CHECK(json_valid(attributes_json)),
                raw119 BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119),
                detail BLOB NOT NULL CHECK(typeof(detail)='blob' AND length(detail)<=65536),
                CHECK((location IN (12,44,45) AND character_id IS NULL)
                    OR (location NOT IN (12,44,45,255) AND character_id IS NOT NULL) OR location=255),
                CHECK(location<>44 OR (slot BETWEEN 0 AND 23 AND count=1
                    AND COALESCE(json_extract(template_json,'$.FateCollection'),0)=1
                    AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2)),
                CHECK(COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=0 OR
                    (COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=1
                    AND json_type(template_json,'$.AccountCommonInventory')='true'
                    AND COALESCE(json_extract(template_json,'$.FateCollection'),0)=0
                    AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2
                    AND json_type(template_json,'$.StackLimit')='integer'
                    AND json_extract(template_json,'$.StackLimit') BETWEEN 1 AND 4294967295
                    AND location IN (45,255) AND typeof(count)='integer' AND count BETWEEN 1 AND 2147483647
                    AND count<=COALESCE(json_extract(template_json,'$.StackLimit'),0))),
                CHECK(location<>45 OR (typeof(slot)='integer' AND slot BETWEEN 0 AND 49
                    AND COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)=1)),
                UNIQUE(character_id,location,slot));
            INSERT INTO local_item_assets(rowid,account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                SELECT rowid,account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail FROM next_item_assets_v8;
            DROP TABLE next_item_assets_v8;
            CREATE UNIQUE INDEX next_item_account_cargo ON local_item_assets(account,slot) WHERE location=12;
            CREATE UNIQUE INDEX next_item_fate_collection ON local_item_assets(account,slot) WHERE location=44;
            CREATE UNIQUE INDEX next_item_common_inventory ON local_item_assets(account,slot) WHERE location=45;
            """,token);
        foreach(var extra in extras)
            await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS \""+extra.Name.Replace("\"","\"\"")+"\";"+extra.Sql,token);
    }
}
