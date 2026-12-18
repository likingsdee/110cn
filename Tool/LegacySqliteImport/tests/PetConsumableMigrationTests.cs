using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PetConsumableMigrationTests
{
    private const string FeedHash="D97E7135ECC340125353D204211E7BEC3E77B7EE2ADA5FAE7F9751F34E477A8F";
    private static LocalItemTemplate Template()=>new(24,LocalItemKind.Stackable,216,271,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,FeedHash)
        {PetConsumable=true,PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet supplies schema17 preserves instances auxiliary graph rolls back and refuses overflow",Migration);
    }

    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Snapshot(SqliteConnection db)
    {
        using var cmd=db.CreateCommand();cmd.CommandText="SELECT rowid,instance_id,template_json,count,location,slot,attributes_json,hex(raw119),hex(detail) FROM local_item_assets ORDER BY rowid";
        using var reader=cmd.ExecuteReader();var rows=new List<object[]>();while(reader.Read()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}return JsonSerializer.Serialize(rows);
    }
    private static async Task Migration()
    {
        foreach(string mode in new[]{"success","failure","overflow","foreignkey","metadata","cargo","trigger"})
        {
            using var file=new HistoricalSqliteFile();
            using var db=file.Open();
            Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
            using(var tx=db.BeginTransaction())
            {foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(16))await step.Apply(db,tx,default);Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',16)",tx);tx.Commit();}
            using(var insert=db.CreateCommand())
            {
                insert.CommandText="""
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                    VALUES(1,'local',0,'Pet','pet',0,1,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                    """;insert.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(LocalGameplayProfile.Empty));insert.ExecuteNonQuery();
            }
            var old=Template() with {PetConsumable=false,FirstBagSlot=65,LastBagSlot=120};
            if(mode=="metadata")old=old with {StackLimit=99};
            var node=JsonSerializer.SerializeToNode(old)!.AsObject();node["FutureMetadata"]="保留";
            for(int i=0;i<(mode=="overflow"?57:2);i++)
            {
                using var insert=db.CreateCommand();insert.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(1,$uid,$template,19,0,$slot,'{\"FutureCore\":17}',zeroblob(119),X'1234')";
                insert.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));insert.Parameters.AddWithValue("$template",node.ToJsonString());insert.Parameters.AddWithValue("$slot",i<56?65+i:3);insert.ExecuteNonQuery();
            }
            Sql(db,"CREATE TABLE supply_audit(n INTEGER); CREATE INDEX supply_count ON local_item_assets(count); CREATE VIEW supply_view AS SELECT instance_id,count FROM local_item_assets; CREATE VIEW supply_view2 AS SELECT * FROM supply_view; CREATE TRIGGER supply_audit_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO supply_audit VALUES(NEW.count); END;");
            if(mode=="foreignkey")Sql(db,"CREATE TABLE foreign_owner(asset TEXT REFERENCES local_item_assets(instance_id));");
            if(mode=="cargo")Sql(db,"UPDATE local_item_assets SET location=2;");
            if(mode=="trigger")Sql(db,"CREATE TRIGGER supply_corrupt AFTER UPDATE ON local_item_assets WHEN NEW.location=7 BEGIN UPDATE local_item_assets SET count=count+1 WHERE rowid=NEW.rowid; END;");
            string before=Snapshot(db);
            if(mode=="failure")
            {
                var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var original=steps[16];
                steps[16]=original with {Apply=async(c,t,k)=>{await original.Apply(c,t,k);throw new InvalidOperationException("after supplies migration");}};
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            }
            else if(mode!="success")await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            if(mode!="success")
            {
                Check.Equal(before,Snapshot(db));using var version=db.CreateCommand();version.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal(16L,(long)version.ExecuteScalar()!);continue;
            }
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            var expected=JsonNode.Parse(before)!.AsArray();int next=216;
            foreach(var row in expected)
            {
                var values=row!.AsArray();var template=JsonNode.Parse(values[2]!.GetValue<string>())!;
                template["FirstBagSlot"]=216;template["LastBagSlot"]=271;template["PetConsumable"]=true;
                values[2]=template.ToJsonString();values[4]=7;values[5]=next++;
            }
            Check.True(JsonNode.DeepEquals(expected,JsonNode.Parse(Snapshot(db))));
            using(var query=db.CreateCommand()){query.CommandText="SELECT COUNT(*) FROM supply_view2";Check.Equal(2L,(long)query.ExecuteScalar()!);}
            string after=Snapshot(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Snapshot(db));
            using(var query=db.CreateCommand()){query.CommandText="SELECT COUNT(*) FROM supply_audit";Check.Equal(2L,(long)query.ExecuteScalar()!);}
        }
    }
}
