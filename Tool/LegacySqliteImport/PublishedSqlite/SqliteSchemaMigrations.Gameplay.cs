using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeGameplayAssetsAsync(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        // Keep published v1-v4 exact. Widen the existing weapon owner table while preserving every UID/raw byte.
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=transaction;
            read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE ((tbl_name='local_weapon_assets' AND type IN ('trigger','index'))
                    OR (type IN ('view','trigger') AND sql LIKE '%local_weapon_assets%')) AND name NOT GLOB 'sqlite_*'
                    AND name NOT IN ('local_equipped_weapons','next_equipped_weapons_insert','next_equipped_weapons_update','next_equipped_weapons_delete')
                ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        // Rebuilding a table with external FK owners requires an explicit migration of those owners.
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {read.Transaction=transaction;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' AND name<>'local_weapon_assets'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));}
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=transaction;read.CommandText="PRAGMA foreign_key_list(\""+table.Replace("\"","\"\"")+"\")";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))
                if(rows.GetString(2)=="local_weapon_assets")throw new InvalidDataException("External weapon asset foreign keys require an explicit owner migration");
        }
        await ExecuteAsync(db,transaction,"""
            ALTER TABLE local_entry_accounts ADD COLUMN asset_revision INTEGER NOT NULL DEFAULT 0 CHECK(asset_revision>=0);
            ALTER TABLE local_entry_accounts ADD COLUMN cargo_capacity INTEGER NOT NULL DEFAULT 0 CHECK(cargo_capacity BETWEEN 0 AND 256);
            ALTER TABLE local_entry_characters ADD COLUMN gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295);
            ALTER TABLE local_entry_characters ADD COLUMN coin INTEGER NOT NULL DEFAULT 0 CHECK(coin BETWEEN 0 AND 4294967295);
            ALTER TABLE local_entry_characters ADD COLUMN personal_capacity INTEGER NOT NULL DEFAULT 152 CHECK(personal_capacity BETWEEN 0 AND 152);
            ALTER TABLE local_entry_characters ADD COLUMN gameplay_json TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(gameplay_json));
            ALTER TABLE local_entry_characters ADD COLUMN receipts_json TEXT NOT NULL DEFAULT '{}' CHECK(json_valid(receipts_json));
            DROP TRIGGER next_equipped_weapons_insert;
            DROP TRIGGER next_equipped_weapons_update;
            DROP TRIGGER next_equipped_weapons_delete;
            DROP VIEW local_equipped_weapons;
            ALTER TABLE local_weapon_assets RENAME TO next_weapon_assets_v4;
            CREATE TABLE local_weapon_assets (
                account TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account),
                character_id INTEGER NULL REFERENCES local_entry_characters(id),
                instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                    AND instance_id<>'00000000000000000000000000000000'),
                template_id INTEGER NOT NULL CHECK(template_id BETWEEN 1 AND 4294967294),
                quality_seed INTEGER NOT NULL CHECK(quality_seed BETWEEN 1 AND 999999998),
                durability INTEGER NOT NULL CHECK(durability>=0 AND durability<=maximum_durability),
                maximum_durability INTEGER NOT NULL CHECK(maximum_durability BETWEEN 1 AND 65535),
                minimum_level INTEGER NOT NULL CHECK(minimum_level BETWEEN 1 AND 255),
                usable_jobs INTEGER NOT NULL CHECK(usable_jobs BETWEEN 1 AND 65535),
                resource_hash TEXT NOT NULL CHECK(length(resource_hash)=64 AND resource_hash NOT GLOB '*[^0-9a-fA-F]*'),
                location INTEGER NOT NULL CHECK(location IN (0,2,3,12,255)),
                slot INTEGER NOT NULL CHECK((location=0 AND slot BETWEEN 9 AND 64) OR (location=3 AND slot=12)
                    OR (location=2 AND slot BETWEEN 0 AND 151) OR (location=12 AND slot BETWEEN 0 AND 255)
                    OR (location=255 AND slot BETWEEN 0 AND 65535)),
                raw119 BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119),
                attributes_json TEXT NOT NULL DEFAULT 'null' CHECK(json_valid(attributes_json)),
                detail BLOB NOT NULL DEFAULT X'' CHECK(typeof(detail)='blob' AND length(detail)<=65536),
                CHECK((location=12 AND character_id IS NULL) OR (location NOT IN (12,255) AND character_id IS NOT NULL) OR location=255),
                UNIQUE(character_id,location,slot));
            CREATE UNIQUE INDEX next_weapon_account_cargo ON local_weapon_assets(account,slot) WHERE location=12;
            INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119)
            SELECT character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119 FROM next_weapon_assets_v4;
            DROP TABLE next_weapon_assets_v4;
            CREATE TABLE local_item_assets (
                account TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account),
                character_id INTEGER NULL REFERENCES local_entry_characters(id),
                instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                    AND instance_id<>'00000000000000000000000000000000'),
                template_json TEXT NOT NULL CHECK(json_valid(template_json)),
                count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295),
                location INTEGER NOT NULL CHECK(location IN (0,2,3,12,255)),
                slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 65535),
                attributes_json TEXT NOT NULL CHECK(json_valid(attributes_json)),
                raw119 BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119),
                detail BLOB NOT NULL CHECK(typeof(detail)='blob' AND length(detail)<=65536),
                CHECK((location=12 AND character_id IS NULL) OR (location NOT IN (12,255) AND character_id IS NOT NULL) OR location=255),
                UNIQUE(character_id,location,slot));
            CREATE UNIQUE INDEX next_item_account_cargo ON local_item_assets(account,slot) WHERE location=12;
            """,token);
        await ExecuteAsync(db,transaction,WeaponCompatibilitySql().Replace("resource_hash=NEW.resource_hash",
            "resource_hash=NEW.resource_hash, attributes_json=CASE WHEN attributes_json='null' THEN 'null' ELSE json_set(attributes_json,'$.QualitySeed',NEW.quality_seed,'$.Durability',NEW.durability) END",StringComparison.Ordinal),token);
        // SQLite rewrites dependent views/triggers on ALTER RENAME. Restore their exact pre-upgrade SQL.
        foreach(var extra in extras)
            await ExecuteAsync(db,transaction,"DROP "+extra.Type+" IF EXISTS \""+extra.Name.Replace("\"","\"\"")+"\";"+extra.Sql,token);
    }
}
