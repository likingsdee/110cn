using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PetBagMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet schema16 relocates legacy artifacts once preserving identities cores and unknown fields",Migration);
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Read(SqliteConnection db)
    {using var command=db.CreateCommand();command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=1";return (string)command.ExecuteScalar()!;}
    private static async Task Migration()
    {
        foreach(bool fail in new[]{true,false})
        {
            using var source=new HistoricalSqliteFile();
            using var db=source.Open();
            Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
            using(var tx=db.BeginTransaction())
            {foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(15))await step.Apply(db,tx,default);Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',15)",tx);tx.Commit();}
            string hash=new('A',64);
            var pet=new LocalSpecialAsset(Guid.NewGuid(),new(100,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,hash),
                7,100,new(0,0),new byte[153].ToImmutableArray(),Pet:new(Guid.NewGuid(),123,"PET",5,90,80,1234,1,2,3,1));
            var artifact=new LocalSpecialAsset(Guid.NewGuid(),new(100,LocalSpecialItemKind.PetArtifact,27,45,1,ushort.MaxValue,hash),
                7,140,new(1234567,37),new byte[153].ToImmutableArray(),Artifact:new(Guid.NewGuid(),27));
            var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([pet,artifact,artifact with {InstanceId=Guid.NewGuid(),Slot=188,Artifact=artifact.Artifact! with {DetailId=Guid.NewGuid()}}])};
            var root=JsonSerializer.SerializeToNode(profile)!.AsObject();root["FutureOwner"]=new JsonArray("保留",123);string before=root.ToJsonString();
            using(var insert=db.CreateCommand())
            {
                insert.CommandText="""
                    INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                    VALUES(1,'local',0,'Pet','pet',0,1,1,9,'{"Values":{}}','AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',38,0,454,207,5,0,100,$profile)
                    """;insert.Parameters.AddWithValue("$profile",before);insert.ExecuteNonQuery();
            }
            if(fail)
            {
                var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var original=steps[15];
                steps[15]=original with {Apply=async (c,t,k)=>{await original.Apply(c,t,k);throw new InvalidOperationException("after pet migration");}};
                await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));Check.Equal(before,Read(db));
                using var version=db.CreateCommand();version.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";Check.Equal(15L,(long)version.ExecuteScalar()!);
            }
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);var migrated=JsonNode.Parse(Read(db))!;
            Check.Equal(100,migrated["SpecialAssets"]!["Items"]![0]!["Slot"]!.GetValue<int>());
            Check.Equal(160,migrated["SpecialAssets"]!["Items"]![1]!["Slot"]!.GetValue<int>());
            Check.Equal(208,migrated["SpecialAssets"]!["Items"]![2]!["Slot"]!.GetValue<int>());
            migrated["SpecialAssets"]!["Items"]![1]!["Slot"]=140;migrated["SpecialAssets"]!["Items"]![2]!["Slot"]=188;
            Check.True(JsonNode.DeepEquals(root,migrated));string after=Read(db);
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(after,Read(db));
        }
    }
}
