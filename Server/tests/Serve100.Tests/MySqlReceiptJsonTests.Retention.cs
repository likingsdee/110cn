using System.IO.Compression;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static Task RetentionDependencies()
    {
        string room=$"dungeon-death:{Guid.NewGuid():N}:1:0:0:";
        string source=JsonSerializer.Serialize(new {Source=LocalDungeonCombatRules.Source,Version=LocalDungeonCombatRules.Version});
        string ordinary="{\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":0}}";
        var prerequisite=new LocalRewardReceipt(room+"402",source,ordinary,10);
        var terminal=new LocalRewardReceipt(room+"403",source[..^1]+",\"ScriptTerminal\":{\"PrerequisiteActors\":[402]}}","{\"RoomCleared\":true}",11);
        var unknown=new LocalRewardReceipt($"dungeon-death:{Guid.NewGuid():N}:1:0:0:402",source,ordinary[..^1]+",\"FutureProof\":{}}",12);
        var values=new[]{prerequisite,terminal,unknown}.ToImmutableDictionary(row=>row.Key);
        Check.Equal(0,MySqlStateStore.SelectRetiredReceiptKeys(values,[],CancellationToken.None).Count);
        values=values.Remove(terminal.Key);
        Check.True(MySqlStateStore.SelectRetiredReceiptKeys(values,[],CancellationToken.None).SetEquals([prerequisite.Key]));
        Check.Equal(0,MySqlStateStore.SelectRetiredReceiptKeys(values,[prerequisite.Key],CancellationToken.None).Count);

        // Live serialized LocalDungeonDeathReceiptResult omits FirstHunt (or writes null) when no first-hunt triggered.
        string omittedFirstHunt="{\"Actor\":415,\"ExperienceAward\":0,\"RoomCleared\":false,\"DungeonCleared\":false,\"Maps\":[100000355],\"ClearElapsedMilliseconds\":0,\"Totals\":[0,0,0,0],\"Drops\":[],\"DropRuleHash\":\"\"}";
        string nullFirstHunt="{\"Actor\":416,\"ExperienceAward\":0,\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":null}";
        string triggeredFirstHunt="{\"Actor\":417,\"ExperienceAward\":0,\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":1}}";
        string invalidFirstHunt="{\"Actor\":418,\"ExperienceAward\":0,\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":\"unexpected\"}";
        string liveRun=$"dungeon-death:{Guid.NewGuid():N}:0:1:0:";
        var liveValues=new[]
        {
            new LocalRewardReceipt(liveRun+"415",source,omittedFirstHunt,13),
            new LocalRewardReceipt(liveRun+"416",source,nullFirstHunt,14),
            new LocalRewardReceipt(liveRun+"417",source,triggeredFirstHunt,15),
            new LocalRewardReceipt(liveRun+"418",source,invalidFirstHunt,16)
        }.ToImmutableDictionary(row=>row.Key);
        Check.True(MySqlStateStore.SelectRetiredReceiptKeys(liveValues,[],CancellationToken.None).SetEquals([liveRun+"415",liveRun+"416"]));

        // CleanupBossActor only protects its referenced boss actor (2028), not unrelated trash monsters (2008) in the same room.
        string abyssRoom=$"dungeon-death:{Guid.NewGuid():N}:3:1:0:";
        var trash=new LocalRewardReceipt(abyssRoom+"2008",source,ordinary,20);
        var boss=new LocalRewardReceipt(abyssRoom+"2028",source,ordinary,21);
        var pillar=new LocalRewardReceipt(abyssRoom+"2029",source[..^1]+",\"CleanupBossActor\":2028}","{\"RoomCleared\":true,\"DungeonCleared\":true}",22);
        var nullCleanup=new LocalRewardReceipt(abyssRoom+"2030",source[..^1]+",\"CleanupBossActor\":null}","{\"RoomCleared\":true,\"DungeonCleared\":false}",23);
        var abyssValues=new[]{trash,boss,pillar,nullCleanup}.ToImmutableDictionary(row=>row.Key);
        Check.True(MySqlStateStore.SelectRetiredReceiptKeys(abyssValues,[],CancellationToken.None).SetEquals([trash.Key]));
        return Task.CompletedTask;
    }
    private static async Task RetiredRunArchive()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease);
        string run=Guid.NewGuid().ToString("N");
        string pickup=$"dungeon-pickup:{run}:1:0:0:402";
        string ordinary=$"dungeon-death:{run}:1:0:0:402";
        string referenced=$"dungeon-death:{run}:1:0:0:403";
        string cleared=$"dungeon-death:{run}:1:0:0:404";
        string first=$"dungeon-death:{run}:1:0:0:405";
        LocalRewardReceipt Death(string key,string result)=>new(key,JsonSerializer.Serialize(new
            {Source=LocalDungeonCombatRules.Source,Version=LocalDungeonCombatRules.Version}),result,10);
        var receipts=new[]
        {
            new LocalRewardReceipt(pickup,"pickup","picked",10),
            Death(ordinary,"{\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":0}}"),
            Death(referenced,"{\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":0}}"),
            Death(cleared,"{\"RoomCleared\":true,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":0}}"),
            Death(first,"{\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":1}}"),
            new LocalRewardReceipt("dungeon-first-hunt:v1:1:1:1",$"{{\"DeathKey\":\"{referenced}\"}}","observed",10)
        };
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var insert=db.CreateCommand();
            insert.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,@no,@json)";
            insert.Parameters.Add("@no",MySqlDbType.Int32);
            insert.Parameters.Add("@json",MySqlDbType.LongBlob);
            for(int i=0;i<receipts.Length;i++)
            {
                insert.Parameters["@no"].Value=i+1;
                insert.Parameters["@json"].Value=JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,LocalRewardReceipt>{{receipts[i].Key,receipts[i]}});
                Check.Equal(1,await insert.ExecuteNonQueryAsync(token));
            }
        }
        using(var write=await BeginLockedWriteAsync(lease,token))
            Check.Equal(2,await store.CompactRetiredReceiptHistoryAsync(write.Connection,write.Transaction,Character,[],token,minimumAppends:0));
        Check.Equal(6,(await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token)).Count);
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var sql=db.CreateCommand();
            sql.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1";
            Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
            sql.CommandText="CREATE TRIGGER reject_archive BEFORE INSERT ON local_character_receipt_archives FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='archive rollback'";
            await sql.ExecuteNonQueryAsync(token);
            await Check.ThrowsAsync<MySqlException>(async()=>
            {
                using var write=await BeginLockedWriteAsync(lease,token);
                await store.CompactRetiredReceiptHistoryAsync(write.Connection,write.Transaction,Character,[],token,minimumAppends:0);
                write.Commit();
            });
            sql.CommandText="DROP TRIGGER reject_archive";await sql.ExecuteNonQueryAsync(token);
            // The delete and the later move execute in one wire batch. A move
            // failure must also roll back the previous delete and verified archive.
            sql.CommandText="CREATE TRIGGER reject_retained_move BEFORE UPDATE ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='move rollback'";
            await sql.ExecuteNonQueryAsync(token);
            await Check.ThrowsAsync<MySqlException>(async()=>
            {
                using var write=await BeginLockedWriteAsync(lease,token);
                await store.CompactRetiredReceiptHistoryAsync(write.Connection,write.Transaction,Character,[],token,minimumAppends:0);
                write.Commit();
            });
            sql.CommandText="DROP TRIGGER reject_retained_move";await sql.ExecuteNonQueryAsync(token);
            sql.CommandText="SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1";
            Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        }
        Check.Equal(6,(await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token)).Count);
        using(var write=await BeginLockedWriteAsync(lease,token))
        {
            Check.Equal(2,await store.CompactRetiredReceiptHistoryAsync(write.Connection,write.Transaction,Character,[],token,minimumAppends:0));
            write.Commit();
        }
        var hot=await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token);
        Check.Equal(4,hot.Count);
        Check.True(!hot.ContainsKey(pickup)&&!hot.ContainsKey(ordinary));
        Check.True(hot.ContainsKey(referenced)&&hot.ContainsKey(cleared)&&hot.ContainsKey(first));
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var query=db.CreateCommand();
            query.CommandText="SELECT payload_gzip,payload_sha256,block_count FROM local_character_receipt_archives WHERE character_id=1 ORDER BY archive_no";
            await using var rows=await query.ExecuteReaderAsync(token);
            Check.True(await rows.ReadAsync(token));
            byte[] gzip=rows.GetFieldValue<byte[]>(0);
            Check.Bytes(SHA256.HashData(gzip),rows.GetFieldValue<byte[]>(1));
            Check.Equal(2,rows.GetInt32(2));
            using var zipped=new GZipStream(new MemoryStream(gzip),CompressionMode.Decompress);
            using var decoded=new MemoryStream();await zipped.CopyToAsync(decoded,token);
            using var archive=JsonDocument.Parse(decoded.ToArray());
            var documents=archive.RootElement.EnumerateArray()
                .Select(block=>Encoding.UTF8.GetString(block.GetProperty("Document").GetBytesFromBase64())).ToArray();
            Check.True(documents.Any(document=>document.Contains(pickup,StringComparison.Ordinal))
                &&documents.Any(document=>document.Contains(ordinary,StringComparison.Ordinal)));
            Check.True(!await rows.ReadAsync(token));
        }
        await AppendAsync(lease,store,new LocalRewardReceipt("later","input","result",11),token);
        Check.Equal(5,(await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token)).Count);
        for(int cycle=0;cycle<2;cycle++)
        {
            await using(var db=await fixture.Factory.OpenAsync(token))
            {
                using var sql=db.CreateCommand();
                sql.CommandText="SELECT COALESCE(MAX(append_no),0) FROM local_character_receipt_appends WHERE character_id=1";
                int number=Convert.ToInt32(await sql.ExecuteScalarAsync(token));
                sql.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,@no,@json)";
                sql.Parameters.Add("@no",MySqlDbType.Int32);sql.Parameters.Add("@json",MySqlDbType.LongBlob);
                for(int i=0;i<64;i++)
                {
                    string key=$"dungeon-pickup:{Guid.NewGuid():N}:1:0:0:402";
                    sql.Parameters["@no"].Value=++number;
                    sql.Parameters["@json"].Value=JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,LocalRewardReceipt>{{key,new(key,"source","picked",11)}});
                    await sql.ExecuteNonQueryAsync(token);
                }
            }
            var owner=Guid.NewGuid();
            var candidate=(await store.ReadOfflineReceiptCandidatesAsync(0,8,token)).Single();
            Check.Equal((long)Character,candidate.CharacterId);
            using(var login=await store.PrepareLoginAsync(owner,token))login.Commit();
            Check.Equal(69,(await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token)).Count);
            Check.Equal(0,(await store.ReadOfflineReceiptCandidatesAsync(0,8,token)).Count);
            Check.True(await store.TryArchiveOfflineReceiptsAsync(candidate,token) is null);
            await store.ReleaseOwnerAsync(owner,token);

            var restarted=new MySqlStateStore(lease);
            candidate=(await restarted.ReadOfflineReceiptCandidatesAsync(0,8,token)).Single();
            using(var held=await BeginLockedWriteAsync(lease,token))
                Check.True(await restarted.TryArchiveOfflineReceiptsAsync(candidate,token) is null);
            var completed=await restarted.TryArchiveOfflineReceiptsAsync(candidate,token);
            Check.True(completed is not null && completed.ReceiptGeneration!=candidate.ReceiptGeneration);
            Check.True(await restarted.TryArchiveOfflineReceiptsAsync(candidate,token) is null);
            var retained=await ColdReadAsync(fixture.Factory,new MySqlStateStore(lease),token);
            Check.Equal(5,retained.Count);
            Check.True(retained.ContainsKey(referenced)&&retained.ContainsKey(cleared)&&retained.ContainsKey(first));
        }
    }

    private static async Task RetentionWriteCost()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await ActivateAsync(fixture.Factory,token);
        var store=new MySqlStateStore(lease);
        const int prefix=128;
        string Pickup(int actor)=>$"dungeon-pickup:0123456789abcdef0123456789abcdef:1:0:0:{actor}";
        byte[] Document(params string[] keys)=>JsonSerializer.SerializeToUtf8Bytes(keys.ToDictionary(
            key=>key,key=>new {Key=key,Input="source",Result="result",Grants=Array.Empty<object>(),FutureField="保留"}),
            new JsonSerializerOptions {WriteIndented=true});
        var original=Enumerable.Range(1,prefix).Select(i=>Document($"keep:{i}")).ToList();
        original.AddRange([Document(Pickup(1)),Document(Pickup(2)),Document("keep:moved-a"),Document("keep:moved-b"),
            Document(Pickup(3),"keep:mixed"),Document(Pickup(4)),Document("keep:tail")]);
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var sql=db.CreateCommand();
            sql.CommandText="INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,@no,@json)";
            sql.Parameters.Add("@no",MySqlDbType.Int32);sql.Parameters.Add("@json",MySqlDbType.LongBlob);
            for(int i=0;i<original.Count;i++)
            {
                sql.Parameters["@no"].Value=i+1;sql.Parameters["@json"].Value=original[i];
                await sql.ExecuteNonQueryAsync(token);
            }
        }
        using var write=await BeginLockedWriteAsync(lease,token);
        using var query=write.Connection.CreateCommand();query.Transaction=write.Transaction;
        async Task<long[]> WriteCounts()
        {
            query.CommandText="SHOW SESSION STATUS WHERE Variable_name IN ('Com_delete','Com_insert','Com_update')";
            await using var rows=await query.ExecuteReaderAsync(token);
            var counts=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            while(await rows.ReadAsync(token))counts.Add(rows.GetString(0),long.Parse(rows.GetString(1)));
            return [counts["Com_delete"],counts["Com_insert"],counts["Com_update"]];
        }
        var before=await WriteCounts();
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        Check.Equal(4,await store.CompactRetiredReceiptHistoryAsync(write.Connection,write.Transaction,Character,[],token));
        elapsed.Stop();
        var after=await WriteCounts();
        Console.WriteLine($"receipt retention blocks={original.Count} removed=4 delete={after[0]-before[0]} insert={after[1]-before[1]} update={after[2]-before[2]} elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F1}");
        query.CommandText="SELECT append_no,receipts_json FROM local_character_receipt_appends WHERE character_id=1 ORDER BY append_no";
        await using(var rows=await query.ExecuteReaderAsync(token))
        {
            int no=0;
            foreach(int index in Enumerable.Range(0,prefix).Concat([prefix+2,prefix+3,prefix+4,prefix+6]))
            {
                Check.True(await rows.ReadAsync(token));Check.Equal(++no,rows.GetInt32(0));
                byte[] bytes=rows.GetFieldValue<byte[]>(1);
                if(index!=prefix+4)Check.Bytes(original[index],bytes);
                else
                {
                    using var document=JsonDocument.Parse(bytes);
                    var mixed=document.RootElement.EnumerateObject().Single();
                    Check.Equal("keep:mixed",mixed.Name);Check.Equal("保留",mixed.Value.GetProperty("FutureField").GetString());
                }
            }
            Check.True(!await rows.ReadAsync(token));
        }
        // Session counters include the archive INSERT plus generation-seal
        // INSERTs from three deleted rows and the OLD/NEW sides of four updates.
        Check.True(after[1]-before[1]<=1+3+2*4,"Retention reinserted unaffected history.");
        query.CommandText="SELECT payload_gzip FROM local_character_receipt_archives WHERE character_id=1";
        var payload=(byte[])(await query.ExecuteScalarAsync(token))!;
        using var zipped=new GZipStream(new MemoryStream(payload),CompressionMode.Decompress);
        using var archive=await JsonDocument.ParseAsync(zipped,cancellationToken:token);
        var blocks=archive.RootElement.EnumerateArray().ToArray();
        int[] archivedIndices=[prefix,prefix+1,prefix+4,prefix+5];
        Check.Equal(archivedIndices.Length,blocks.Length);
        for(int i=0;i<blocks.Length;i++)
        {
            Check.Equal(archivedIndices[i]+1,blocks[i].GetProperty("AppendNo").GetInt32());
            Check.Bytes(original[archivedIndices[i]],blocks[i].GetProperty("Document").GetBytesFromBase64());
        }
        write.Commit();
    }

    private static async Task ReceiptArchiveUpgrade()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using(var lease=await ActivateAsync(fixture.Factory,token)) { }
        await using var db=await fixture.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        var initial=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        sql.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int currentFormat=Convert.ToInt32(await sql.ExecuteScalarAsync(token));
        sql.CommandText="DROP TABLE local_character_receipt_archives; UPDATE s9a1_storage_state SET format_version=2 WHERE singleton=1";
        await sql.ExecuteNonQueryAsync(token);
        async Task Upgrade()=>await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId,activeCloudOnly:true);
        await Upgrade();
        await Upgrade();
        sql.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        Check.Equal(MySqlSchemaMigrations.FormatVersion,Convert.ToInt32(await sql.ExecuteScalarAsync(token)));
        sql.CommandText="DROP TABLE local_character_receipt_archives";await sql.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(Upgrade);
    }

    private static async Task SlowSqlOptimizationRules()
    {
        // 1. AiScriptIndex=0 的普通怪死亡回执可正常回收，非 0 脚本怪严格保留
        string run = $"dungeon-death:{Guid.NewGuid():N}:0:1:0:";
        string baseSource = JsonSerializer.Serialize(new { Source = LocalDungeonCombatRules.Source, Version = LocalDungeonCombatRules.Version });
        string ordinaryResult = "{\"RoomCleared\":false,\"DungeonCleared\":false,\"FirstHunt\":{\"Kind\":0}}";
        var zeroAi = new LocalRewardReceipt(run + "401", baseSource[..^1] + ",\"AiScriptIndex\":0}", ordinaryResult, 10);
        var nullAi = new LocalRewardReceipt(run + "402", baseSource[..^1] + ",\"AiScriptIndex\":null}", ordinaryResult, 11);
        var nonZeroAi = new LocalRewardReceipt(run + "403", baseSource[..^1] + ",\"AiScriptIndex\":2}", ordinaryResult, 12);
        var deathMap = new[] { zeroAi, nullAi, nonZeroAi }.ToImmutableDictionary(r => r.Key);
        var retired = MySqlStateStore.SelectRetiredReceiptKeys(deathMap, [], CancellationToken.None);
        Check.True(retired.SetEquals([zeroAi.Key, nullAi.Key]), "AiScriptIndex=0/null must be retired while AiScriptIndex!=0 stays protected");

        // 2. 碎片小块合并（120 个 ~2KB 保留块 + 10 个废弃块 -> 合并为少数 ~64KB 大块且保留全部键值与未知字段）
        var rawBlocks = new List<(int AppendNo, byte[] Raw)>();
        var valuesBuilder = ImmutableDictionary.CreateBuilder<string, LocalRewardReceipt>(StringComparer.Ordinal);
        string pad = new string('X', 1800);
        int seq = 0;
        for (int i = 0; i < 120; i++)
        {
            string k = $"keep:settlement:{i}";
            var r = new LocalRewardReceipt(k, pad, "ok", i + 1);
            valuesBuilder.Add(k, r);
            byte[] doc = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                [k] = new { Key = k, Input = pad, Result = "ok", Revision = i + 1, FutureField = $"保留-{i}" }
            });
            rawBlocks.Add((++seq, doc));
        }
        var removableSet = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 10; i++)
        {
            string k = $"dungeon-pickup:0123456789abcdef0123456789abcdef:0:1:0:{500 + i}";
            var r = new LocalRewardReceipt(k, "in", "picked", 200 + i);
            valuesBuilder.Add(k, r);
            removableSet.Add(k);
            byte[] doc = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, LocalRewardReceipt> { [k] = r });
            rawBlocks.Add((++seq, doc));
        }

        var gen = ImmutableArray.Create(new byte[32]);
        var plan = await MySqlStateStore.BuildPreparedCompactionAsync(
            7, gen, valuesBuilder.ToImmutable(), rawBlocks, removableSet, mergeFragments: true, CancellationToken.None);
        Check.True(plan is not null);
        Check.Equal(10, plan!.RemovedKeyCount);
        Check.True(plan.ArchiveChunks.Count >= 1, "Retired blocks must still produce GZip archive chunks");
        Check.True(plan.RebuiltTailBlocks is not null && plan.RebuiltTailBlocks.Count <= 10,
            $"120 small 2KB blocks must compact into <=10 ~64KB blocks, got {plan.RebuiltTailBlocks?.Count}");

        // 核对合并后块中的全部 120 个键及未知 FutureField 完整无损
        var mergedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (byte[] block in plan.RebuiltTailBlocks!)
        {
            using var parsed = JsonDocument.Parse(block);
            foreach (var prop in parsed.RootElement.EnumerateObject())
            {
                Check.True(mergedKeys.Add(prop.Name));
                Check.True(prop.Value.TryGetProperty("FutureField", out var ff) && ff.GetString()!.StartsWith("保留-", StringComparison.Ordinal));
            }
        }
        Check.Equal(120, mergedKeys.Count);

        // 3. 前缀复用验证：已合并的大块（>=48KB）再次运行时直接跳过不重写，且无收益时不触发写事务
        var alreadyCompacted = new List<(int AppendNo, byte[] Raw)>();
        for (int i = 0; i < plan.RebuiltTailBlocks.Count; i++)
            alreadyCompacted.Add((i + 1, plan.RebuiltTailBlocks[i]));
        var noWork = await MySqlStateStore.BuildPreparedCompactionAsync(
            7, gen, plan.ExpectedRetained, alreadyCompacted, [], mergeFragments: true, CancellationToken.None);
        Check.True(noWork is null, "Already compacted history with no retired keys must return null and skip write tx");

        // 在大块末尾追加 40 个碎片小块 -> 验证前面的大块进入 UnchangedPrefixCount 被复用
        var withTailFragments = new List<(int AppendNo, byte[] Raw)>(alreadyCompacted);
        var valuesWithTail = plan.ExpectedRetained.ToBuilder();
        int largePrefixExpected = alreadyCompacted.TakeWhile(b => b.Raw.Length >= 48 * 1024).Count();
        Check.True(largePrefixExpected >= 1, "Compacted history must contain >=48KB reusable prefix blocks");
        for (int i = 0; i < 40; i++)
        {
            string k = $"keep:tail:{i}";
            valuesWithTail.Add(k, new LocalRewardReceipt(k, "small", "ok", 500 + i));
            byte[] doc = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, LocalRewardReceipt> { [k] = valuesWithTail[k] });
            withTailFragments.Add((withTailFragments.Count + 1, doc));
        }
        var tailPlan = await MySqlStateStore.BuildPreparedCompactionAsync(
            7, gen, valuesWithTail.ToImmutable(), withTailFragments, [], mergeFragments: true, CancellationToken.None);
        Check.True(tailPlan is not null);
        Check.Equal(largePrefixExpected, tailPlan!.UnchangedPrefixCount);
        Check.True(tailPlan.RebuiltTailBlocks is not null && tailPlan.RebuiltTailBlocks.Count <= 4);

        // 4. 副本拾取热路径零临时表 JSON 解析验证（跳过大字段并精确读取 4 标量 + inventory_limit）
        var sampleCheckpoint = new LocalDungeonCheckpoint("test-policy", "{\"Dungeon\":100003305}", 4200u);
        var sampleGameplay = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            GoldExpansion = 12,
            Progression = LocalGameplayProfile.Empty.Progression with { Hp = 78900 },
            DungeonCheckpoint = sampleCheckpoint
        };
        byte[] gpBytes = JsonSerializer.SerializeToUtf8Bytes(sampleGameplay);
        var parsedGp = MySqlStateStore.ParsePickupGameplayFields(gpBytes, readCheckpoint: true);
        Check.True(parsedGp.Initialized);
        Check.Equal(78900UL, parsedGp.Hp);
        Check.Equal(12L, parsedGp.GoldExpansion);
        Check.Equal(sampleCheckpoint, parsedGp.Checkpoint);

        byte[] statsBytes = JsonSerializer.SerializeToUtf8Bytes(new LocalCharacterStats(
            ImmutableDictionary<string, long>.Empty.Add("hp_max", 99999).Add("inventory_limit", 775600)));
        Check.Equal(775600L, MySqlStateStore.ParsePickupInventoryLimit(statsBytes));

        Check.Throws<InvalidDataException>(() => MySqlStateStore.ParsePickupGameplayFields("{bad-json"u8, readCheckpoint: false));
    }
}
