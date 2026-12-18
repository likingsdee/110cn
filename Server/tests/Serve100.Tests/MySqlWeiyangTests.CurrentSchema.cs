using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlWeiyangTests
{
    private static async Task CurrentActiveSchema()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,CloudAccountSchema.Manifest.Split(','),token);
        await using var db=await fixture.Factory.OpenAsync(token);
        // Only these two empty tables differ from the current published schema.
        // Keep append-format 2, both generated digest pairs and the real guards.
        foreach(string name in new[]{"local_item_assets","local_asset_position_registry"})
        {
            await Execute(db,$"DROP TABLE `{name}`");
            await Execute(db,MySqlSchemaDefinition.PreWeiyangLocalEntry.Single(t=>t.Name==name).CreateSql);
        }
        await SeedPayloads(db);
        var titleTemplate=new LocalItemTemplate(400330359,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true};
        var title=LocalTitleEnchantCore.WithState(new(Guid.Parse("ea90edb6-681b-4469-a7bf-a36acbbde573"),titleTemplate,1,0,41,
            new(123456,45),new byte[119].ToImmutableArray(),[]),new(10012,174,new string('B',64)));
        byte[] baseBytes=Encoding.UTF8.GetBytes(" {\"old\":{\"Future\":1,\"Future\":2}}\t\r\n");
        byte[] appendBytes=Encoding.UTF8.GetBytes("\n{\"new\":{\"Value\":\"雪\"}} ");
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                UPDATE local_item_assets SET template_json=@template,attributes_json=@attributes,raw119=@raw,detail=X''
                  WHERE instance_id=@uid;
                INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(317,@base);
                INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(317,1,@append);
                INSERT INTO accounts(account_mid,account,password_salt,password_hash,iterations,created_utc)
                  VALUES(17,'weiyang_current',REPEAT(X'11',32),REPEAT(X'22',32),600000,'2026-11-11 00:00:00.000000');
                UPDATE local_entry_accounts SET mileage=321,mileage_by_cashshop=20,today_mileage=7 WHERE account='cloud:17';
                UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=17,writer_connection=NULL
                  WHERE singleton=1
                """;
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(title.Template));
            seed.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(title.Attributes));
            seed.Parameters.AddWithValue("@raw",title.Raw119.ToArray());seed.Parameters.AddWithValue("@uid",title.InstanceId.ToString("N"));
            seed.Parameters.AddWithValue("@base",baseBytes);seed.Parameters.AddWithValue("@append",appendBytes);
            await seed.ExecuteNonQueryAsync(token);
        }
        initial=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        var before=await ReadPayloads(db);string[] receiptsBefore=await ReceiptFacts();string[] accountBefore=await AccountFacts();
        var(connectionString,_,_)=await MySqlTestDatabase.LoadProfileAsync(token);
        const string variable="S9A1_MYSQL_WEIYANG_CURRENT_UPGRADE";
        string? previous=Environment.GetEnvironmentVariable(variable);
        string root=Path.Combine(Program.Work,"mysql-weiyang-current",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"config"));
        try
        {
            Environment.SetEnvironmentVariable(variable,new MySqlConnectionStringBuilder(connectionString){Database=fixture.Schema}.ConnectionString);
            await File.WriteAllTextAsync(Path.Combine(root,"config","server.json"),JsonSerializer.Serialize(new
            {
                Storage=new{Provider="MySql",MySql=new{Database=fixture.Schema,ServerUuid=fixture.Factory.ServerUuid,
                    DatabaseId=initial.DatabaseId,MaintenanceConnectionStringEnvironmentVariable=variable}}
            }),token);
            for(int attempt=0;attempt<2;attempt++)
            {
                Check.Equal(0,await Serve100.Host.Program.Main(["--root",root,"--upgrade-cloud-database"]));
                Check.Equal(initial,(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!);
                var payloadsAfter=await ReadPayloads(db);var receiptsAfter=await ReceiptFacts();var accountAfter=await AccountFacts();
                Check.True(before.SequenceEqual(payloadsAfter),"Inventory migration changed existing payload bytes.");
                Check.True(receiptsBefore.SequenceEqual(receiptsAfter),"Inventory migration changed receipt bytes or generated digests.");
                Check.True(accountBefore.SequenceEqual(accountAfter),"Inventory migration changed credentials or campaign wallet.");
                await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,initial.Modules,token);
            }
            // Cold normal row deserialization retains typed title state and its
            // native pair, independently of the pre-migration object instance.
            await using(var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,initial.DatabaseId,token,expectedModules:initial.Modules))
            {
                var store=new MySqlStateStore(lease);
                using var select=db.CreateCommand();select.CommandText="""
                    SELECT instance_id,template_json,`count`,location,slot,attributes_json,raw119,detail
                      FROM local_item_assets WHERE instance_id=@uid
                    """;
                select.Parameters.AddWithValue("@uid",title.InstanceId.ToString("N"));
                await using var reader=await select.ExecuteReaderAsync(token);Check.True(await reader.ReadAsync(token));
                var read=typeof(MySqlStateStore).GetMethod("ReadLocalItemAsset",BindingFlags.NonPublic|BindingFlags.Instance)!;
                var restored=(LocalItemAsset)read.Invoke(store,[reader,0])!;
                Check.True(LocalItemRules.Same(title,restored));LocalTitleEnchantCore.Validate(restored);
            }
            await CheckNewInventoryRules(db);
        }
        finally{Environment.SetEnvironmentVariable(variable,previous);}

        async Task<string[]> ReceiptFacts()
        {
            var result=new List<string>();
            foreach(var (table,bytes) in new[]{("local_character_receipts",baseBytes),("local_character_receipt_appends",appendBytes)})
            {
                using var query=db.CreateCommand();query.CommandText=$"SELECT receipts_json,receipts_length,receipts_sha256 FROM {table} WHERE character_id=317";
                await using var reader=await query.ExecuteReaderAsync(token);Check.True(await reader.ReadAsync(token));
                byte[] actual=(byte[])reader.GetValue(0),digest=(byte[])reader.GetValue(2);
                Check.Bytes(bytes,actual);Check.Equal((ulong)bytes.Length,reader.GetUInt64(1));Check.Bytes(SHA256.HashData(bytes),digest);
                result.Add(Convert.ToHexString(actual)+":"+reader.GetUInt64(1)+":"+Convert.ToHexString(digest));
                Check.True(!await reader.ReadAsync(token));
            }
            return result.ToArray();
        }
        async Task<string[]> AccountFacts()
        {
            using var query=db.CreateCommand();query.CommandText="""
                SELECT CONCAT_WS('|',mileage,mileage_by_cashshop,today_mileage,
                  (SELECT CONCAT_WS(':',account_mid,HEX(account),HEX(password_salt),HEX(password_hash),iterations,created_utc)
                    FROM accounts WHERE account_mid=17)) FROM local_entry_accounts WHERE account='cloud:17'
                """;
            return [(string)(await query.ExecuteScalarAsync(token))!];
        }
    }
}
