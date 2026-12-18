using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MedalDropTests
{
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;c.ExecuteNonQuery();}
    private static string Image(SqliteConnection db)
    {
        using var c=db.CreateCommand();c.CommandText="SELECT rowid,instance_id,template_json,count,location,slot,attributes_json,hex(raw119),hex(detail) FROM local_item_assets ORDER BY rowid";
        using var r=c.ExecuteReader();var rows=new List<object[]>();while(r.Read()){var row=new object[r.FieldCount];r.GetValues(row);rows.Add(row);}return JsonSerializer.Serialize(rows);
    }
    private static async Task Migration()
    {
        foreach(string mode in new[]{"success","failure","foreignkey","metadata","trigger"})
        {
            string path=Path.Combine(Program.Work,"medal-migration-"+mode+"-"+Guid.NewGuid().ToString("N")+".db");
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.Counter,default);
            using(var tx=db.BeginTransaction())
            {
                foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(24))await step.Apply(db,tx,default);
                Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',24)",tx);tx.Commit();
            }
            using(var insert=db.CreateCommand())
            {
                insert.CommandText="""
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                    VALUES(1,'local',0,'Medal','medal',0,100,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                    """;
                insert.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(LocalGameplayProfile.Empty));insert.ExecuteNonQuery();
            }
            var template=Template;if(mode=="metadata")template=template with {StackLimit=2};
            var node=JsonSerializer.SerializeToNode(template)!.AsObject();node["FutureMetadata"]="保留";
            Guid firstUid=Guid.NewGuid();
            for(int i=0;i<58;i++)
            {
                using var insert=db.CreateCommand();insert.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(1,$uid,$template,1,$location,$slot,'{\"FutureCore\":17}',zeroblob(119),X'1234')";
                insert.Parameters.AddWithValue("$uid",(i==0?firstUid:Guid.NewGuid()).ToString("N"));insert.Parameters.AddWithValue("$template",node.ToJsonString());
                insert.Parameters.AddWithValue("$location",i<56?0:i==56?2:3);insert.Parameters.AddWithValue("$slot",i<56?9+i:i==56?0:32);insert.ExecuteNonQuery();
            }
            var drop=new LocalDungeonGroundDrop(1,0,0,402,1,"historical-medal-death",new(0,Template,123,0));
            var receipt=new LocalRewardReceipt("historical-medal-pickup","complete-old-input",
                JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(drop,9)),9){Grants=[new(firstUid,Template.TemplateId,0,9,1)]};
            string receipts=JsonSerializer.Serialize(new Dictionary<string,LocalRewardReceipt>{{receipt.Key,receipt}});
            using(var save=db.CreateCommand())
            {save.CommandText="UPDATE local_entry_characters SET receipts_json=$receipts WHERE id=1";save.Parameters.AddWithValue("$receipts",receipts);save.ExecuteNonQuery();}
            void CheckHistoricalReceipt()
            {
                using var read=db.CreateCommand();read.CommandText="SELECT receipts_json FROM local_entry_characters WHERE id=1";
                string actual=(string)read.ExecuteScalar()!;Check.Equal(receipts,actual);
                var stored=JsonSerializer.Deserialize<Dictionary<string,LocalRewardReceipt>>(actual)![receipt.Key];
                Check.Equal(receipt.Grants[0],stored.Grants.Single());Check.Equal(receipt.Result,stored.Result);
                Check.Equal(receipt.Input,stored.Input);Check.Equal(receipt.Revision,stored.Revision);
            }
            Sql(db,"CREATE TABLE medal_audit(n INTEGER); CREATE INDEX medal_count ON local_item_assets(count); CREATE VIEW medal_view AS SELECT instance_id,count FROM local_item_assets; CREATE VIEW medal_view2 AS SELECT * FROM medal_view; CREATE TRIGGER medal_audit_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO medal_audit VALUES(NEW.count); END;");
            if(mode=="foreignkey")Sql(db,"CREATE TABLE medal_foreign(asset TEXT REFERENCES local_item_assets(instance_id));");
            if(mode=="trigger")Sql(db,"CREATE TRIGGER medal_corrupt AFTER UPDATE ON local_item_assets WHEN NEW.location=38 BEGIN UPDATE local_item_assets SET detail=X'9999' WHERE rowid=NEW.rowid; END;");
            string before=Image(db);
            if(mode=="failure")
            {
                var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var original=steps[32];
                steps[32]=original with {Apply=async(c,t,k)=>{await original.Apply(c,t,k);throw new InvalidOperationException("after medal migration");}};
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            }
            else if(mode!="success")await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            if(mode!="success")
            {
                Check.Equal(before,Image(db));CheckHistoricalReceipt();using var c=db.CreateCommand();c.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal(24L,(long)c.ExecuteScalar()!);continue;
            }
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            var expected=JsonNode.Parse(before)!.AsArray();int slot=0;
            foreach(var row in expected.Take(56)){row![4]=38;row[5]=slot++;}
            Check.True(JsonNode.DeepEquals(expected,JsonNode.Parse(Image(db))));
            CheckHistoricalReceipt();
            using(var c=db.CreateCommand()){c.CommandText="SELECT COUNT(*) FROM medal_view2";Check.Equal(58L,(long)c.ExecuteScalar()!);c.CommandText="SELECT COUNT(*) FROM medal_audit";Check.Equal(56L,(long)c.ExecuteScalar()!);}
            string after=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Image(db));
            // Database and Game agree on the admitted medal partition; gems and ordinary equipment cannot leak into it.
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_item_assets SET slot=56 WHERE location=38 AND slot=55"));
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_item_assets SET count=2 WHERE location=38 AND slot=0"));
            Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_item_assets SET template_json=json_set(template_json,'$.WornSlot',14) WHERE location=38 AND slot=0"));
        }
    }
}
