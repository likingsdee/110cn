using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    // Disposable real-MySQL exercise, using the same restricted test profile as the main regression harness.
    // It never accepts a production profile or an existing destination schema.
    private static async Task<int> AsuraSelfTest(string profilePath,string blueprintPath,string output,GiftProgressionCatalog? progression=null)
    {
        using var document=JsonDocument.Parse(File.ReadAllBytes(profilePath));var root=document.RootElement;
        string controlName=root.GetProperty("database").GetString()!;
        if(!controlName.StartsWith("s9a1_test_",StringComparison.Ordinal))throw new InvalidDataException("Use the restricted s9a1_test_ control profile");
        string connection=root.GetProperty("connectionString").GetString()!;Guid server=root.GetProperty("serverUuid").GetGuid();
        var controlFactory=new MySqlConnectionFactory(connection,controlName,server);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));var token=timeout.Token;
        await using var control=await controlFactory.OpenAsync(token,dedicated:true);
        using(var q=new MySqlCommand("SELECT CURRENT_ROLE()",control))
            if(await q.ExecuteScalarAsync(token) is not string role||role!="NONE")throw new InvalidDataException("Test credential must have no active roles");
        using(var q=new MySqlCommand("SHOW GRANTS",control))
        await using(var reader=await q.ExecuteReaderAsync(token))
        {
            bool granted=false;
            while(await reader.ReadAsync(token))
            {
                string grant=reader.GetString(0);int recipient=grant.IndexOf(" TO ",StringComparison.Ordinal);
                if(recipient<0||grant.Contains("WITH GRANT OPTION",StringComparison.Ordinal))throw new InvalidDataException("Unexpected test credential grant");
                string permission=grant[..recipient];
                if(permission=="GRANT USAGE ON *.*")continue;
                if(!permission.EndsWith(" ON `s9a1\\_test\\_%`.*",StringComparison.Ordinal))throw new InvalidDataException("Test credential must be restricted to s9a1_test_");
                granted=true;
            }
            if(!granted)throw new InvalidDataException("Missing restricted test grant");
        }
        string schema="s9a1_test_asura_"+Guid.NewGuid().ToString("N");
        var options=new MySqlConnectionStringBuilder(connection){Database=schema};
        var factory=new MySqlConnectionFactory(options.ConnectionString,schema,server);
        using(var q=new MySqlCommand($"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin",control))await q.ExecuteNonQueryAsync(token);
        try
        {
            var state=await MySqlSchemaMigrations.PrepareAsync(factory,CloudAccountSchema.Manifest.Split(','),token,expectedDatabaseId:null,freshCloudOnly:true);
            await MySqlReleaseInitialization.InitializeAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
            await MySqlStorageActivation.ActivateFreshCloudAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest);
            var profile=new Profile(options.ConnectionString,schema,server,state.DatabaseId);
            var blueprint=JsonSerializer.Deserialize<AsuraBlueprint>(File.ReadAllBytes(blueprintPath))??throw new InvalidDataException("Missing gift blueprint");
            await using(var lease=await MySqlWriteLease.AcquireAsync(factory,state.DatabaseId,token,CloudAccountSchema.Manifest))
            {
                using(var write=await lease.BeginWriteAsync(token,operation:"SeedAsuraSyntheticAccounts"))
                {
                    using var seed=new MySqlCommand("INSERT INTO accounts(account_mid,account,password_salt,password_hash,iterations,created_utc) VALUES(1,'asura_test1',REPEAT(0x01,32),REPEAT(0x02,32),600000,UTC_TIMESTAMP(6)),(2,'asura_test2',REPEAT(0x01,32),REPEAT(0x02,32),600000,UTC_TIMESTAMP(6)),(3,'asura_test3',REPEAT(0x01,32),REPEAT(0x02,32),600000,UTC_TIMESTAMP(6))",write.Connection,write.Transaction);
                    await seed.ExecuteNonQueryAsync(token);write.Commit();
                }
                var store=new MySqlStateStore(lease);await store.InitializeAsync(token);await store.InitializeLocalEntryAsync(token);
                Guid owner=Guid.NewGuid();
                try
                {
                    LocalAccountSnapshot account;
                    using(var login=await store.PrepareLoginAsync(owner,"cloud:1",token)){account=login.Proposed;login.Commit();}
                    using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,token)){account=roster.Proposed;roster.Commit();}
                    var initial=new LocalCharacterTemplate(0,blueprint.Stats,blueprint.ResourceHash);
                    using(var create=await store.PrepareCreateAsync(account,"旧角色保留",initial,1,token)){create.Commit();}
                }
                finally{await store.ReleaseOwnerAsync(owner,token);}
                owner=Guid.NewGuid();
                try{using var login=await store.PrepareLoginAsync(owner,"cloud:3",token);login.Commit();}
                finally{await store.ReleaseOwnerAsync(owner,token);}
                // Retain an unknown nested gameplay field byte-for-byte through the entire bulk grant.
                using(var write=await lease.BeginWriteAsync(token,operation:"SeedAsuraUnknownGameplay"))
                {
                    using var seed=new MySqlCommand("UPDATE local_entry_characters SET gameplay_json=@json WHERE id=1",write.Connection,write.Transaction);
                    var node=JsonSerializer.SerializeToNode(LocalGameplayProfile.Empty)!.AsObject();node["FutureModule"]=JsonNode.Parse("{\"Nested\":[1,2,3]}");
                    seed.Parameters.AddWithValue("@json",JsonSerializer.SerializeToUtf8Bytes(node));await seed.ExecuteNonQueryAsync(token);write.Commit();
                }
                AsuraSnapshot before;
                Row originalCharacter;
                await using(var db=await factory.OpenAsync(token))
                {
                    before=await ReadAsuraSnapshot(profile,db,null,token);
                    originalCharacter=await ReadOriginalAsuraTestCharacter(db,token);
                }
                var plan=PlanAsura(before,blueprint,Guid.NewGuid(),blueprint.Created);byte[] bytes=J(plan);
                DurableJson(output+".plan.json",plan);
                if(plan.Recipients.Count!=3||plan.Insertions.Count(r=>r.Table=="local_entry_accounts")!=1
                    ||plan.Recipients.Any(r=>r.CharacterId==1))throw new Exception("Registered/empty/uninitialized account coverage failed");
                // A stale complete row is rejected without updating the new characters.
                using(var write=await lease.BeginWriteAsync(token,operation:"CheckAsuraStaleSnapshot"))
                {
                    using(var change=new MySqlCommand("UPDATE local_entry_characters SET revision=revision+1 WHERE id=1",write.Connection,write.Transaction))await change.ExecuteNonQueryAsync(token);
                    try{CompareAsuraRows(before.Rows,(await ReadAsuraSnapshot(profile,write.Connection,write.Transaction,token)).Rows);throw new Exception("Stale snapshot accepted");}
                    catch(InvalidDataException){}
                }
                bool failed=false;
                try
                {
                    using var write=await lease.BeginWriteAsync(token,operation:"TestAsuraAtomicSqlRollback");
                    await WriteAsuraRows(profile,write.Connection,write.Transaction,plan,bytes,true,token);write.Commit();
                }
                catch(MySqlException e) when(e.SqlState=="45000"){failed=true;}
                if(!failed)throw new Exception("Gift SQL failure was not injected");
                await using(var db=await factory.OpenAsync(token))
                {
                    var rolledBack=await ReadAsuraSnapshot(profile,db,null,token);CompareAsuraRows(before.Rows,rolledBack.Rows);
                    if(rolledBack.Receipts.Count!=0||await ReadFoundation(db,null,"110cn-asura-plan:"+plan.Operation,token) is not null)throw new Exception("Gift rollback leaked receipt");
                }
                var original=new IOException("Synthetic lost COMMIT response after real server commit");
                try
                {
                    using var write=await lease.BeginWriteAsync(token,operation:"TestAsuraLostCommitResponse");
                    await WriteAsuraRows(profile,write.Connection,write.Transaction,plan,bytes,false,token);
                    write.Commit(()=>{write.Transaction.Commit();throw original;});
                    throw new Exception("Lost COMMIT response was not injected");
                }
                catch(IOException e) when(ReferenceEquals(e,original)){}
                await using(var db=await factory.OpenAsync(token))
                {
                    await VerifyAsuraReceipt(db,null,plan,bytes,token);
                    await VerifyAsuraInsertions(db,null,plan,token);
                    var committed=await ReadAsuraSnapshot(profile,db,null,token);CompareAsuraRows(ExpectedAsuraRows(plan),committed.Rows);
                    CompareAsuraRows([originalCharacter],[await ReadOriginalAsuraTestCharacter(db,token)]);
                    using(var unchanged=new MySqlCommand("SELECT gameplay_json FROM local_entry_characters WHERE id=1",db))
                    {
                        var node=JsonSerializer.SerializeToNode(LocalGameplayProfile.Empty)!.AsObject();node["FutureModule"]=JsonNode.Parse("{\"Nested\":[1,2,3]}");
                        if(await unchanged.ExecuteScalarAsync(token) is not byte[] raw||!raw.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(node)))throw new Exception("Original unknown gameplay bytes changed");
                    }
                    if(PlanAsura(committed,blueprint,Guid.NewGuid(),blueprint.Created).Recipients.Count!=0)throw new Exception("Replanning grants the same campaign twice");
                }
                // Match the official login, selection and complete asset loading path after the uncertain result.
                await AsuraColdRead(lease,plan,token);
                await using(var db=await factory.OpenAsync(token))
                {
                    await VerifyAsuraReceipt(db,null,plan,bytes,token);
                    var after=await ReadAsuraSnapshot(profile,db,null,token);
                    if(PlanAsura(after,blueprint,Guid.NewGuid(),blueprint.Created).Recipients.Count!=0)throw new Exception("Cold read changed campaign eligibility");
                }
                if(progression is not null)await TestGiftProgression(profile,lease,plan,progression,token);
                using var contention=new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                try{await using var other=await MySqlWriteLease.AcquireAsync(factory,state.DatabaseId,contention.Token,CloudAccountSchema.Manifest);throw new Exception("Concurrent writer admitted");}
                catch(OperationCanceledException){}
                catch(InvalidOperationException e) when(e.Message=="Another process holds the S9A1 MySQL schema or writer lock."){}
            }
            DurableJson(output,new{Passed=true,Accounts=3,GiftCharacters=3,ExistingCharactersPreserved=1,
                EmptyAndUninitializedAccounts=true,FullRowAndUnknownJsonPreserved=true,SqlFailureRollback=true,
                SyntheticLostCommitResponseRecovered=true,PermanentReceiptReplanNoDuplicates=true,OfficialColdRead=true,WriterLockContention=true,
                MainlineAndSlotRepair=progression is not null,
                ClientUi="NOT_OBSERVED",ToolSha256=Hash(File.ReadAllBytes(typeof(Program).Assembly.Location)),BlueprintSha256=Hash(File.ReadAllBytes(blueprintPath))});
            Console.WriteLine("PASS real MySQL:3 registered accounts, complete grant rollback, lost-COMMIT receipt recovery, duplicate suppression, preserved original character and official cold read");
            return 0;
        }
        finally
        {
            await factory.ClearPoolAsync();
            using var cleanup=new MySqlCommand($"DROP DATABASE `{schema}`",control){CommandTimeout=120};await cleanup.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
    private static async Task<Row> ReadOriginalAsuraTestCharacter(MySqlConnection db,CancellationToken token)
    {
        using var q=new MySqlCommand("SELECT * FROM local_entry_characters WHERE id=1",db);
        await using var reader=await q.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))throw new InvalidDataException("Original synthetic character is missing");
        return R("local_entry_characters",Enumerable.Range(0,reader.FieldCount).Select(i=>(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray());
    }
}
