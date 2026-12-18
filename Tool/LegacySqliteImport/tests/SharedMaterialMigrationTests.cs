using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;

namespace Serve100.Tests;

internal static class SharedMaterialMigrationTests
{
    private static LocalItemTemplate Crystal=>new(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared material schema v8 preserves v7 assets mailbox receipts and rolls back full DDL failure",Upgrade);
    }
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=SqliteWindowsLoader.DatabasePath(path),Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static long Number(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static string Rows(string path,string sql)
    {
        using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<string>();
        while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        return string.Join('\n',rows.Order(StringComparer.Ordinal));
    }
    private static string Image(string path)
    {
        string schema=Rows(path,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name");var tables=new List<string>();
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";using var reader=command.ExecuteReader();while(reader.Read())tables.Add(reader.GetString(0));}
        return Number(path,"PRAGMA user_version")+"\n"+schema+"\n"+string.Join('\n',tables.Select(t=>t+":"+Rows(path,"SELECT * FROM \""+t.Replace("\"","\"\"",StringComparison.Ordinal)+"\"")));
    }
    private static async Task Upgrade()
    {
        string path=HistoricalLocalDatabaseFixture.CreateIn(ProtectedSqliteWorkspace.Root,3);
        try
        {
            var store=new SqliteStateStore(path);await store.InitializeAsync(default);
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            using(var db=Open(path))using(var tx=db.BeginTransaction())
            {
                foreach(var step in steps.Skip(3).Take(4))await step.Apply(db,tx,default);
                using var marker=db.CreateCommand();marker.Transaction=tx;marker.CommandText="UPDATE next_schema_modules SET version=7 WHERE module='local-entry'";marker.ExecuteNonQuery();tx.Commit();
            }
            var identity=Guid.Parse("12345678-1122-3344-5566-778899aabbcc");var raw=new byte[119];raw[50]=0xa5;raw[118]=0x5a;
            var attributes=new LocalItemAttributes(0,0,Binding:1,ExpiresAt:4102444800,Locked:true);
            var delivery=LocalMailboxRules.Deliver(200,LocalMailboxState.Empty,"legacy:shared",new("SYSTEM","Old material","Kept attachment",8,[new(Crystal,2,new(0,0))]),17);
            var profile=(LocalGameplayProfile.Empty with {Mailbox=delivery.Next}).MaterializePendingAssets(()=>Guid.Parse("99887766-5544-3322-1100-aabbccddeeff"));
            var receipt=new LocalRewardReceipt("legacy:reward","original-input","original-result",7){Grants=[new(identity,3033,0,121,4)]};
            using(var db=Open(path))using(var update=db.CreateCommand())
            {
                update.CommandText="""
                    INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                        VALUES(200,$uid,$template,4,0,121,$attributes,$raw,X'112233');
                    UPDATE local_entry_characters SET gold=1234,gameplay_json=$profile,receipts_json=$receipts;
                    UPDATE local_entry_accounts SET asset_revision=3;
                    """;
                update.Parameters.AddWithValue("$uid",identity.ToString("N"));update.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Crystal));
                update.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(attributes));update.Parameters.AddWithValue("$raw",raw);
                update.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));update.Parameters.AddWithValue("$receipts",JsonSerializer.Serialize(ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(receipt.Key,receipt)));update.ExecuteNonQuery();
            }
            const string accountSql="SELECT account,owner,epoch,phase,selected_id,cera,asset_revision,cargo_capacity FROM local_entry_accounts";
            string weaponSql;
            using(var db=Open(path))using(var columns=db.CreateCommand())
            {
                columns.CommandText="PRAGMA table_info(local_weapon_assets)";using var reader=columns.ExecuteReader();var names=new List<string>();
                while(reader.Read())names.Add("\""+reader.GetString(1).Replace("\"","\"\"")+"\"");
                weaponSql="SELECT "+string.Join(',',names)+" FROM local_weapon_assets";
            }
            string original=Image(path),accounts=Rows(path,accountSql),characters=Rows(path,"SELECT * FROM local_entry_characters"),items=Rows(path,"SELECT * FROM local_item_assets"),weapons=Rows(path,weaponSql);
            var published=steps[7];steps[7]=published with {Apply=async(db,tx,token)=>
            {await published.Apply(db,tx,token);using var update=db.CreateCommand();update.Transaction=tx;update.CommandText="UPDATE local_entry_characters SET gold=0,revision=99";update.ExecuteNonQuery();throw new InvalidOperationException("shared schema DDL fault");}};
            using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(original,Image(path));Check.Equal(7L,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            // Compare the historical v8 step before later published migrations add fields or normalize JSON.
            using(var db=Open(path))using(var tx=db.BeginTransaction())
            {
                await published.Apply(db,tx,default);
                using var marker=db.CreateCommand();marker.Transaction=tx;marker.CommandText="UPDATE next_schema_modules SET version=8 WHERE module='local-entry'";marker.ExecuteNonQuery();tx.Commit();
            }
            Check.Equal(8L,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(accounts,Rows(path,accountSql));Check.Equal(characters,Rows(path,"SELECT * FROM local_entry_characters"));
            Check.Equal(items,Rows(path,"SELECT * FROM local_item_assets"));Check.Equal(weapons,Rows(path,weaponSql));Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_shared_material_assets"));
            await store.InitializeLocalEntryAsync(default);Check.Equal((long)steps.Length,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM local_entry_accounts WHERE length(game_options)=0 AND oculus_guide_bindings_json='[]'"));
            var account=await store.ReadLocalEntryAsync(Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),7,default);var assets=await store.ReadAssetsAsync(account,default);
            var old=assets.Items.Single();Check.Equal(identity,old.InstanceId);Check.Equal((ushort)121,old.Slot);Check.Equal(attributes,old.Attributes);Check.Bytes(raw,old.Raw119.ToArray());Check.Bytes([0x11,0x22,0x33],old.Detail.ToArray());
            Check.True(LocalItemRules.SameReceipt(receipt,assets.Receipts[receipt.Key]));Check.Equal(profile.ReservedAssets().Single().InstanceId,account.Selected!.Gameplay.ReservedAssets().Single().InstanceId);
            string upgraded=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
        }
        finally
        {
            File.Delete(path+"-shm");
            File.Delete(path+"-wal");
            File.Delete(path);
        }
    }
}
