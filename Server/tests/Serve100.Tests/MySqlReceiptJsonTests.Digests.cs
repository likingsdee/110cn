using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlReceiptJsonTests
{
    private static async Task DocumentDigests()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await ActivateAsync(fixture.Factory, token);
        var store = new MySqlStateStore(lease);
        byte[] original = Encoding.UTF8.GetBytes("{\"old\":{\"Key\":\"old\",\"Input\":\"i\",\"Result\":\"r\",\"Revision\":1,\"Future\":\"甲\"}} \n");
        await SetStoredAsync(fixture.Factory, original, token);
        using (var write = await BeginLockedWriteAsync(lease, token))
        {
            var before = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token);
            Check.Equal(ExpectedDocumentDigest([original]), before.Memo!.Digest);
            var next = await store.SaveReceiptJsonAsync(write.Connection, write.Transaction, Character,
                before.Values.Add(NewReceipt.Key, NewReceipt), before.Memo, token);
            Check.True(next is not null);
            Check.True(next!.Segments.IsEmpty && next.SegmentDigests.IsEmpty,
                "Append retained the physical history instead of its lightweight owner seal");
            Check.True(next.RetainedBytes >= next.Length, "Cache charge omitted the parsed history size");
            using var export = write.Connection.CreateCommand();
            export.Transaction = write.Transaction;
            export.CommandText = "SELECT receipts_json FROM local_character_receipt_appends WHERE character_id=1 AND append_no=1";
            byte[] added = (byte[])(await export.ExecuteScalarAsync(token))!;
            Check.Equal(ExpectedDocumentDigest([original, added]), next.Digest);
            var readback = await store.ReadReceiptJsonAsync(write.Connection, write.Transaction, Character, token, next);
            Check.Equal(next.Digest, readback.Memo!.Digest);
        }
        Check.Bytes(original, await ReadStoredAsync(fixture.Factory, token));
        Check.Equal(1, (await ColdReadAsync(fixture.Factory, store, token)).Count);
        // Even an unknown-field change with the same UTF-8 length must invalidate the memo.
        byte[] changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original).Replace("甲", "乙", StringComparison.Ordinal));
        Check.Equal(original.Length, changed.Length);
        await SetStoredAsync(fixture.Factory, changed, token);
        using var retry = await BeginLockedWriteAsync(lease, token);
        var actual = await store.ReadReceiptJsonAsync(retry.Connection, retry.Transaction, Character, token);
        Check.Equal(ExpectedDocumentDigest([changed]), actual.Memo!.Digest);
        Check.True(actual.Memo.Digest != ExpectedDocumentDigest([original]));
    }

    private static string ExpectedDocumentDigest(byte[][] documents)
    {
        // Independent encoding: each ordered block hashes the prior identity,
        // its little-endian byte length and the digest of its original bytes.
        byte[] prior = SHA256.HashData("S9A1-ReceiptDocuments-v2\0"u8);
        foreach (var document in documents)
        {
            using var encoded = new MemoryStream();
            encoded.Write(prior);
            var length = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(length, document.LongLength);
            encoded.Write(length);
            encoded.Write(SHA256.HashData(document));
            prior = SHA256.HashData(encoded.ToArray());
        }
        return Convert.ToHexStringLower(prior);
    }
}
