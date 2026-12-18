using System.Text.Json;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private static async Task<int> StorySqlSelfTest(string testProfile,string planPath,string output)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(testProfile));var root=doc.RootElement;
        string controlName=root.GetProperty("database").GetString()!;
        if(!controlName.StartsWith("s9a1_test_",StringComparison.Ordinal))throw new InvalidDataException("Restricted s9a1_test_ profile required");
        string connection=root.GetProperty("connectionString").GetString()!;Guid server=root.GetProperty("serverUuid").GetGuid();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));var token=timeout.Token;
        var controlFactory=new MySqlConnectionFactory(connection,controlName,server);await using var control=await controlFactory.OpenAsync(token,dedicated:true);
        using(var q=new MySqlCommand("SELECT CURRENT_ROLE()",control))if(await q.ExecuteScalarAsync(token) is not string role||role!="NONE")throw new InvalidDataException("Test profile has active roles");
        using(var q=new MySqlCommand("SHOW GRANTS",control))
        await using(var reader=await q.ExecuteReaderAsync(token))
        {
            bool granted=false;
            while(await reader.ReadAsync(token))
            {
                string grant=reader.GetString(0);int recipient=grant.IndexOf(" TO ",StringComparison.Ordinal);
                if(recipient<0||grant.Contains("WITH GRANT OPTION",StringComparison.Ordinal))throw new InvalidDataException("Unexpected test profile grant");
                string permission=grant[..recipient];if(permission=="GRANT USAGE ON *.*")continue;
                if(!permission.EndsWith(" ON `s9a1\\_test\\_%`.*",StringComparison.Ordinal))throw new InvalidDataException("Profile is not restricted to s9a1_test_");granted=true;
            }
            if(!granted)throw new InvalidDataException("Missing isolated test permission");
        }
        string schema="s9a1_test_story_"+Guid.NewGuid().ToString("N");
        var options=new MySqlConnectionStringBuilder(connection){Database=schema};var factory=new MySqlConnectionFactory(options.ConnectionString,schema,server);
        using(var q=new MySqlCommand($"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin",control))await q.ExecuteNonQueryAsync(token);
        try
        {
            var state=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),token,expectedDatabaseId:null,freshCloudOnly:true);
            await MySqlReleaseInitialization.InitializeAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
            await MySqlStorageActivation.ActivateFreshCloudAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
            var profile=new Profile(options.ConnectionString,schema,server,state.DatabaseId);
            var original=JsonSerializer.Deserialize<StoryPlan>(File.ReadAllBytes(planPath))!;
            var selected=original.Before.Characters.Zip(original.After).Where(p=>!p.First.Cells.SequenceEqual(p.Second.Cells)).Take(2).ToArray();
            if(selected.Length!=2)throw new InvalidDataException("A reviewed two-character changed fixture is required");
            var pure=Replace(selected[0].First,("id",60000),("storage_slot",99),("name","StoryPure110"),("name_key",Bytes("STORYPURE110")));
            var ids=selected.Select(p=>Number(p.First,"id")).ToArray();
            await using(var lease=await MySqlWriteLease.AcquireAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest))
            {
                using(var write=await lease.BeginWriteAsync(token,operation:"SeedStoryRepairFixture"))
                {
                    foreach(var account in selected.Select(p=>Blob(p.First,"account")).DistinctBy(Convert.ToHexString))
                    {
                        using var q=new MySqlCommand("INSERT INTO local_entry_accounts(account,selected_id,epoch,phase) VALUES(@account,NULL,0,0)",write.Connection,write.Transaction);q.Parameters.AddWithValue("@account",account);await q.ExecuteNonQueryAsync(token);
                    }
                    foreach(var row in selected.Select(p=>p.First).Append(pure))await InsertRow(write.Connection,write.Transaction,row,token);
                    await AddFoundation(write.Connection,write.Transaction,"95jp-import:"+original.ImportOperation,J(new{intent=new{Operation=original.ImportOperation,
                        profile.DatabaseId,profile.Database,Source=original.SourceSha256,PlanSha256=original.OriginalPlanSha256}}),token);
                    await AddFoundation(write.Connection,write.Transaction,"95jp-source:"+original.ImportOperation,Bytes("synthetic sealed95 SQL fixture"),token);write.Commit();
                }
                StorySnapshot before;
                await using(var db=await factory.OpenAsync(token))before=await ReadStorySnapshot(profile,db,null,token);
                var after=before.Characters.Select(row=>ids.Contains(Number(row,"id"))?Replace(row,
                    ("gameplay_json",Blob(selected.Single(p=>Number(p.First,"id")==Number(row,"id")).Second,"gameplay_json")),("revision",Number(row,"revision")+1)):row).ToList();
                var plan=original with {Operation=Guid.NewGuid(),SourceExportSha256=Hash(Bytes("synthetic sealed95 SQL fixture")),Before=before,After=after};byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(plan,Json);
                try
                {
                    using var write=await lease.BeginWriteAsync(token,operation:"TestStoryStaleCompleteRow");
                    using(var q=new MySqlCommand("UPDATE local_entry_characters SET x=x+1 WHERE id=@id",write.Connection,write.Transaction)){q.Parameters.AddWithValue("@id",ids[0]);await q.ExecuteNonQueryAsync(token);}
                    await WriteStory(write.Connection,write.Transaction,plan,bytes,false,token);throw new Exception("Stale complete row was accepted");
                }
                catch(InvalidDataException e) when(e.Message=="Story complete-row CAS failed"){}
                await BeforeUnchanged();
                try
                {
                    using var write=await lease.BeginWriteAsync(token,operation:"TestStorySqlRollback");await WriteStory(write.Connection,write.Transaction,plan,bytes,true,token);throw new Exception("SQL failure injection did not fire");
                }
                catch(MySqlException e) when(e.Number==1644){}
                await BeforeUnchanged();
                var lost=new IOException("Synthetic lost story COMMIT response");
                try
                {
                    using var write=await lease.BeginWriteAsync(token,operation:"TestStoryUnknownCommit");await WriteStory(write.Connection,write.Transaction,plan,bytes,false,token);
                    write.Commit(()=>{write.Transaction.Commit();throw lost;});throw new Exception("Unknown COMMIT injection did not fire");
                }
                catch(IOException e) when(ReferenceEquals(e,lost)){}
                await using(var db=await factory.OpenAsync(token,dedicated:true))
                {
                    SameRows(after,(await ReadStorySnapshot(profile,db,null,token)).Characters);
                    using var q=new MySqlCommand("SELECT `value` FROM foundation_state WHERE `key`=@key",db);q.Parameters.AddWithValue("@key",Bytes(StoryReceiptKey(plan)));
                    if(await q.ExecuteScalarAsync(token) is not byte[] receipt||!receipt.AsSpan().SequenceEqual(StoryReceipt(plan,bytes)))throw new Exception("Unknown COMMIT durable receipt differs");
                    VerifyStoryProgress(plan,await ReadStorySnapshot(profile,db,null,token));
                }
                // Later unrelated legitimate progress remains acceptable on a
                // receipt replay. It is never replaced by the old planned JSON.
                await using(var db=await factory.OpenAsync(token,dedicated:true))
                {
                    using(var q=new MySqlCommand("UPDATE local_entry_characters SET revision=revision+1,x=x+2 WHERE id=@id",db)){q.Parameters.AddWithValue("@id",ids[0]);await q.ExecuteNonQueryAsync(token);}
                    VerifyStoryProgress(plan,await ReadStorySnapshot(profile,db,null,token));
                }
                async Task BeforeUnchanged()
                {
                    await using var db=await factory.OpenAsync(token,dedicated:true);SameRows(before.Characters,(await ReadStorySnapshot(profile,db,null,token)).Characters);
                    using var q=new MySqlCommand("SELECT COUNT(*) FROM foundation_state WHERE `key`=@key",db);q.Parameters.AddWithValue("@key",Bytes(StoryReceiptKey(plan)));
                    if(Convert.ToInt64(await q.ExecuteScalarAsync(token))!=0)throw new Exception("Rolled-back story receipt survived");
                }
            }
            DurableJson(output,new{Passed=true,Changed=2,Pure110Preserved=true,CompleteRowCas=true,SqlFailureRollback=true,LostCommitOriginalException=true,
                DurableReceiptColdRead=true,LaterProgressReplayPreserved=true,ToolSha256=FileHashMaterial(typeof(Program).Assembly.Location)});
            Console.WriteLine("PASS isolated MySQL story repair: full-row CAS, rollback, lost COMMIT receipt, pure110 and later progress");return 0;
        }
        finally
        {
            await factory.ClearPoolAsync();using var cleanup=new MySqlCommand($"DROP DATABASE `{schema}`",control){CommandTimeout=120};await cleanup.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
