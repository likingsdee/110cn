using System.Diagnostics;
using System.Globalization;
using System.Text;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task LongHistoryVerificationCost()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        const int documents = 453;
        const int repetitions = 12;
        string future = new('X', 6000);
        int historyBytes = 2;
        await using (var setup = await fixture.Factory.OpenAsync(token))
        {
            using var insert = setup.CreateCommand();
            insert.CommandText = "INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(1,@number,@json)";
            var number = insert.Parameters.Add("@number", MySqlDbType.Int32);
            var json = insert.Parameters.Add("@json", MySqlDbType.LongBlob);
            for (int index = 1; index <= documents; index++)
            {
                byte[] bytes = Encoding.UTF8.GetBytes("{\"history:" + index + "\":{\"Key\":\"history:" + index +
                    "\",\"Input\":\"i\",\"Result\":\"r\",\"Revision\":9,\"Future\":\"" + future + "\"}} \n");
                historyBytes += bytes.Length;
                number.Value = index;
                json.Value = bytes;
                Check.Equal(1, await insert.ExecuteNonQueryAsync(token));
            }
        }
        var store = new MySqlStateStore(lease);
        var initial = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.Equal(documents, initial.Values.Count);
        Check.True(initial.Memo!.Segments.IsEmpty && initial.Memo.SegmentDigests.IsEmpty);
        Check.Equal(historyBytes, initial.Memo.Length);

        long hotAllocated;
        await using (var db = await fixture.Factory.OpenAsync(token))
        await using (var tx = await db.BeginTransactionAsync(token))
        {
            // Warm the connector/JIT before measuring only real SQL fingerprint reads.
            await store.ReadReceiptJsonAsync(db, tx, Character, token);
            var watch = Stopwatch.StartNew();
            long allocated = GC.GetTotalAllocatedBytes(true);
            for (int index = 0; index < repetitions; index++)
            {
                var read = await store.ReadReceiptJsonAsync(db, tx, Character, token);
                Check.True(ReferenceEquals(initial.Values, read.Values));
            }
            hotAllocated = (GC.GetTotalAllocatedBytes(true) - allocated) / repetitions;
            Console.WriteLine($"RECEIPT_COST phase=hot documents={documents + 1} historyBytes={historyBytes} iterations={repetitions} allocatedPerRead={hotAllocated} millisecondsPerRead={watch.Elapsed.TotalMilliseconds / repetitions:F3}");
        }

        // A complete append performs constant-sized generation checks and
        // reads only the newly inserted physical block back.
        using (var write = await BeginLockedWriteAsync(lease, token))
        {
            var watch = Stopwatch.StartNew();
            long allocated = GC.GetTotalAllocatedBytes(true);
            var before = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token);
            var expected = await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character,
                before.Values.Add(NewReceipt.Key, NewReceipt), before.Memo, token);
            var actual = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, expected);
            long appendAllocated = GC.GetTotalAllocatedBytes(true) - allocated;
            Check.Equal(documents + 1, actual.Values.Count);
            Console.WriteLine($"RECEIPT_COST phase=append documents={documents + 1} historyBytes={historyBytes} allocated={appendAllocated} milliseconds={watch.Elapsed.TotalMilliseconds:F3}");
            // A same-length unknown-field edit in the middle of a long history
            // cannot reuse either the current-lock proof or final readback.
            using var mutation = write.Connection.CreateCommand();
            mutation.Transaction = write.Transaction;
            mutation.CommandText = "UPDATE local_character_receipt_appends SET receipts_json=REPLACE(receipts_json,'X','Y') WHERE character_id=1 AND append_no=227";
            Check.Equal(1, await mutation.ExecuteNonQueryAsync(token));
            await Check.ThrowsAsync<InvalidDataException>(async () =>
                await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, expected));
        }
        // Rolled-back bytes and the staged new receipt must not survive in the memo.
        var restored = await CacheReadAsync(fixture.Factory, store, Character, token);
        Check.Equal(initial.Memo.Digest, restored.Memo!.Digest);
        Check.Equal(documents, restored.Values.Count);

        // New stores force materialization; each physical document is owned once.
        await CacheReadAsync(fixture.Factory, new MySqlStateStore(lease), Character, token);
        var coldWatch = Stopwatch.StartNew();
        long coldBefore = GC.GetTotalAllocatedBytes(true);
        var cold = await CacheReadAsync(fixture.Factory, new MySqlStateStore(lease), Character, token);
        long coldAllocated = GC.GetTotalAllocatedBytes(true) - coldBefore;
        Check.Equal(initial.Memo.Digest, cold.Memo!.Digest);
        Console.WriteLine($"RECEIPT_COST phase=cold documents={documents + 1} historyBytes={historyBytes} allocated={coldAllocated} milliseconds={coldWatch.Elapsed.TotalMilliseconds:F3}");
        Check.True(hotAllocated < 20_000,
            "Long history fingerprint reads still allocate an individual SHA256 array for every document: " + hotAllocated.ToString(CultureInfo.InvariantCulture));
        Check.True(coldAllocated < 2L * historyBytes,
            "Cold receipt parsing still copies every owned physical document before deserialization: " + coldAllocated.ToString(CultureInfo.InvariantCulture));
    }
}
