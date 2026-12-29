using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private sealed class ReceiptClock : TimeProvider
    {
        internal long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private static async Task ReceiptMaintenanceBudgets()
    {
        var clock = new ReceiptClock();
        var cache = new MySqlStateStore.ReceiptJsonMemoCache(128, 8, clock);
        cache.Put(CacheSmallMemo(1, 64));
        cache.Put(CacheSmallMemo(2, 48));
        clock.Seconds = 500;
        Check.True(cache.Get(1) is not null);
        clock.Seconds = 600;
        Check.Equal(48, cache.Trim(TimeSpan.FromMinutes(10), 128));
        Check.True(cache.Get(2) is null);
        Check.Equal(64, cache.Trim(TimeSpan.FromMinutes(10), 32));
        Check.Equal(0, cache.RetainedBytes);
        Check.False(IdleStorageCacheService.UnderPressure(84, 100, 94, 100));
        Check.True(IdleStorageCacheService.UnderPressure(85, 100, 0, 0));
        Check.True(IdleStorageCacheService.UnderPressure(0, 0, 95, 100));

        var retries = new ReceiptRetrySchedule();
        var candidate = new OfflineReceiptCandidate(1, "local", 9, "abc", false);
        foreach (int delay in new[] { 2, 4, 8, 16, 30, 30 })
        {
            Check.Equal(delay, retries.Failed(candidate));
            Check.True(retries.Waiting(candidate with { ExpiryDue = true }));
            Check.False(retries.Waiting(candidate with { ReceiptGeneration = "new" }));
            Check.False(retries.Waiting(candidate with { CharacterRevision = 10 }));
        }
        retries.Succeeded(1);
        Check.False(retries.Waiting(candidate));

        const int count = 18929;
        Check.True(MySqlStateStore.RequiresReceiptWindow(count, 349L << 20));
        Check.True(MySqlStateStore.RequiresReceiptWindow(80, 17L << 20));
        Check.False(MySqlStateStore.RequiresReceiptWindow(14519, 2L << 20));
        Check.False(MySqlStateStore.RequiresReceiptWindow(128, 4L << 20));
        Check.Equal(512, MySqlStateStore.ReceiptWindowSize(Enumerable.Repeat(100L, count).ToArray()));
        Check.Equal(0, MySqlStateStore.ReceiptWindowSize([4194305L]));
        Check.Equal(256, MySqlStateStore.ReceiptWindowSize(Enumerable.Repeat(16384L, count).ToArray()));
        var blocks = new List<(int AppendNo, byte[] Raw)>();
        string pad = new('x', 13000);
        for (int i = count - 255; i <= count; i++)
        {
            string key = $"dungeon-pickup:0123456789abcdef0123456789abcdef:0:1:0:{i}";
            var receipt = new LocalRewardReceipt(key, pad, "picked", i);
            blocks.Add((i, JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, LocalRewardReceipt> { [key] = receipt })));
        }
        var generation = ImmutableArray.Create(new byte[32]);
        var plan = await MySqlStateStore.MergeReceiptWindowAsync(1, generation, count, blocks, default);
        Check.True(plan is { WindowOnly: true, RemovedKeyCount: 0, ArchiveChunks.Count: 0 });
        Check.Equal(count - 256, plan!.UnchangedPrefixCount);
        Check.Equal(count, plan.SourceRowCount);
        Check.True(plan.RebuiltTailBlocks!.Count < 64);
        Check.Equal(256, plan.RebuiltTailBlocks!.Sum(raw => MySqlStateStore.ReadAppendReceiptValues(raw, default).Count));
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlStateStore.MergeReceiptWindowAsync(1, generation, count + 1, blocks, default));
        blocks[^1] = (count, blocks[0].Raw);
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlStateStore.MergeReceiptWindowAsync(1, generation, count, blocks, default));
    }

    private static async Task ReceiptWindowMySql()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease, fastRuntimePath: true);
        await using var db = await fixture.Factory.OpenAsync(token);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json)
            WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<700)
            SELECT 1, i, JSON_OBJECT(CONCAT('keep:',i), JSON_OBJECT('Key',CONCAT('keep:',i),'Input',REPEAT('x',8100),'Result','ok','Revision',i))
            FROM (SELECT n+700*k AS i FROM numbers CROSS JOIN (SELECT 0 k UNION ALL SELECT 1 UNION ALL SELECT 2) t) source;
            INSERT INTO local_character_receipt_archives(character_id,archive_no,created_at,block_count,payload_sha256,payload_gzip)
            VALUES (1,1,1,1,UNHEX(SHA2('old',256)),'old');
            """;
        await cmd.ExecuteNonQueryAsync(token);
        var candidate = (await store.ReadOfflineReceiptCandidatesAsync(0, 8, token)).Single();
        Check.True(candidate.ExpiryDue);
        var completed = await store.TryArchiveOfflineReceiptsAsync(candidate, token);
        Check.True(completed is { ExpiryDue: false } && completed.ReceiptGeneration != candidate.ReceiptGeneration);
        Check.True(await store.TryArchiveOfflineReceiptsAsync(candidate, token) is null);
        var cold = await ColdReadAsync(fixture.Factory, new MySqlStateStore(lease), token);
        Check.Equal(2100, cold.Count);
        Check.Equal("ok", cold["keep:2100"].Result);
        cmd.CommandText = "SELECT COUNT(*) FROM local_character_receipt_archives WHERE character_id=1";
        Check.Equal(0, Convert.ToInt32(await cmd.ExecuteScalarAsync(token)));
        cmd.CommandText = "SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=1";
        int after = Convert.ToInt32(await cmd.ExecuteScalarAsync(token));
        Check.True(after > 2100 - 512 && after < 2100 - 32);
    }
}
