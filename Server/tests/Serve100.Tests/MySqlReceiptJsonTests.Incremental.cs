using System.Globalization;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task IncrementalPrefixIntegrity()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        await using var external = await fixture.Factory.OpenAsync(token);
        await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "permanent", token);
        var initial = await CacheReadAsync(fixture.Factory, store, Character, token);
        MySqlStateStore.ReceiptJson? abandoned;
        using (var write = await BeginLockedWriteAsync(lease, token))
        {
            var first = new Serve100.Game.LocalRewardReceipt("abandoned", "i", "must disappear", 9);
            var sharedTail = new Serve100.Game.LocalRewardReceipt("same-tail", "i", "identical", 9);
            var one = await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character,
                initial.Values.Add(first.Key, first), initial.Memo, token);
            abandoned = await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character,
                one!.Values.Add(sharedTail.Key, sharedTail), one, token);
            await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, expected: abandoned);
        }
        // Reuse both rolled-back numbers, including byte-identical last JSON.
        // A last-document hash alone cannot prove the preceding abandoned block.
        await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "replacement", token);
        using (var sql = external.CreateCommand())
        {
            sql.CommandText = "INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,3,@json)";
            sql.Parameters.AddWithValue("@json", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                new Dictionary<string, Serve100.Game.LocalRewardReceipt> { ["same-tail"] = abandoned!.Values["same-tail"] }));
            Check.Equal(1, await sql.ExecuteNonQueryAsync(token));
        }
        await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "beyond-abandoned", token);
        await using (var db = await fixture.Factory.OpenAsync(token))
        await using (var tx = await db.BeginTransactionAsync(token))
        {
            var current = await store.ReadReceiptJsonAsync(db, tx, Character, token, candidate: abandoned);
            Check.True(current.Values.ContainsKey("replacement") && !current.Values.ContainsKey("abandoned"));
            await Check.ThrowsAsync<InvalidDataException>(async () =>
                await store.ReadReceiptJsonAsync(db, tx, Character, token, expected: abandoned));
        }
        await using (var oldDb = await fixture.Factory.OpenAsync(token))
        await using (var oldTx = await oldDb.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token))
        {
            var old = await store.ReadReceiptJsonAsync(oldDb, oldTx, Character, token);
            await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "new-snapshot", token);
            var newer = await CacheReadAsync(fixture.Factory, store, Character, token);
            Check.True(newer.Values.ContainsKey("new-snapshot"));
            var historical = await store.ReadReceiptJsonAsync(oldDb, oldTx, Character, token, candidate: newer.Memo);
            Check.Equal(old.Values.Count, historical.Values.Count);
            Check.True(!historical.Values.ContainsKey("new-snapshot"));
        }
        var beforeEdit = await CacheReadAsync(fixture.Factory, store, Character, token);
        using (var edit = external.CreateCommand())
        {
            edit.CommandText = "UPDATE local_character_receipt_appends SET receipts_json=REPLACE(receipts_json,'durable','changed') WHERE character_id=1 AND append_no=1";
            Check.Equal(1, await edit.ExecuteNonQueryAsync(token));
        }
        await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "after-prefix-edit", token);
        var edited = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.Equal("changed", edited.Values["permanent"].Result);
        Check.True(beforeEdit.Memo!.Digest != edited.Memo!.Digest);
        // Concurrent readers and a new store agree on the complete durable proof.
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => CacheReadAsync(fixture.Factory, store, Character, token)));
        var cold = await CacheReadAsync(fixture.Factory, new MySqlStateStore(lease), Character, token);
        foreach (var read in concurrent) Check.Equal(cold.Memo!.Digest, read.Memo!.Digest);
        await ReceiptReuseMeasurements.AppendExternalReceipt(external, Character, "rc-race", token);
        bool armed = true, injected = false;
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "MySqlConnector",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                string sql = (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) as string ?? "";
                if (!armed || activity.OperationName != "Execute" || sql != "SELECT receipt_generation,prefix_generation FROM local_character_receipt_generations WHERE character_id=@id") return;
                armed = false;
                using var edit = external.CreateCommand();
                edit.CommandText = "UPDATE local_character_receipt_appends SET receipts_json=REPLACE(receipts_json,'changed','mutated') WHERE character_id=1 AND append_no=1";
                Check.Equal(1, edit.ExecuteNonQuery());
                injected = true;
            }
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        await using (var db = await fixture.Factory.OpenAsync(token))
        await using (var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token))
            await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
                await store.ReadReceiptJsonAsync(db, tx, Character, token, candidate: cold.Memo));
        Check.True(injected, "The concurrent prefix mutation must occur between the initial seal and suffix read.");
        Check.Equal("mutated", (await CacheReadAsync(fixture.Factory, store, Character, token)).Values["permanent"].Result);
    }

    private static async Task IncrementalHistoryCost()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        const int documents = 5200, repetitions = 30;
        await using var writer = await fixture.Factory.OpenAsync(token);
        for (int first = 1; first <= documents; first += 128)
        {
            using var insert = writer.CreateCommand();
            var sql = new StringBuilder("INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES");
            for (int i = first; i < Math.Min(first + 128, documents + 1); i++)
            {
                if (i != first) sql.Append(',');
                sql.Append($"(1,{i},@j{i})");
                insert.Parameters.Add($"@j{i}", MySqlDbType.LongBlob).Value = Encoding.UTF8.GetBytes(
                    $"{{\"history:{i}\":{{\"Key\":\"history:{i}\",\"Input\":\"i\",\"Result\":\"r\",\"Future\":\"{new string('H', 256)}\"}}}}");
            }
            insert.CommandText = sql.ToString();
            Check.Equal(Math.Min(128, documents - first + 1), await insert.ExecuteNonQueryAsync(token));
        }
        var store = new MySqlStateStore(lease);
        var initial = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.Equal(documents, initial.Values.Count);
        await using var reader = await fixture.Factory.OpenAsync(token);
        async Task<long> HistoryRangeReads()
        {
            using var command = reader.CreateCommand();
            command.CommandText = "SHOW SESSION STATUS LIKE 'Handler_read_next'";
            await using var rows = await command.ExecuteReaderAsync(token);
            Check.True(await rows.ReadAsync(token));
            return long.Parse(rows.GetString(1), CultureInfo.InvariantCulture);
        }
        long start = await HistoryRangeReads();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < repetitions; i++)
        {
            await ReceiptReuseMeasurements.AppendExternalReceipt(writer, Character, $"external:{i}", token);
            await using var tx = await reader.BeginTransactionAsync(token);
            var next = await store.ReadReceiptJsonAsync(reader, tx, Character, token);
            Check.Equal(documents + i + 1, next.Values.Count);
        }
        long transferred = await HistoryRangeReads() - start;
        Console.WriteLine($"RECEIPT_INCREMENTAL historyAppends={documents} iterations={repetitions} rangeRowsRead={transferred} elapsedMs={watch.Elapsed.TotalMilliseconds:F3}");
        Check.True(transferred <= repetitions * 4 + 1,
            $"Incremental receipt reads scanned {transferred} range rows for {repetitions} new blocks over {documents} historical appends.");

        var warm = await CacheReadAsync(fixture.Factory, store, Character, token);
        start = await HistoryRangeReads();
        await using (var tx = await reader.BeginTransactionAsync(token))
        {
            var audit = await store.ReadReceiptJsonAsync(reader, tx, Character, token, fingerprintCache: false);
            Check.Equal(warm.Memo!.Digest, audit.Memo!.Digest);
            Check.True(!ReferenceEquals(warm.Values, audit.Values), "An explicit cold receipt audit reused parsed history.");
        }
        Check.True(await HistoryRangeReads() - start >= documents, "An explicit cold audit did not read the physical history.");
    }
}
