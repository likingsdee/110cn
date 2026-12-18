using System.Text.Json;
using MySqlConnector;

namespace Serve100.Tests;

// Independent raw-byte oracle for assertions, not the production cache/parser.
internal static class ReceiptHistoryTestData
{
    internal static async Task ReplaceAsync(MySqlConnection db, long character, byte[] original)
    {
        await using var tx = await db.BeginTransactionAsync();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.Parameters.AddWithValue("@id", character);
        command.CommandText = "DELETE FROM local_character_receipt_appends WHERE character_id=@id";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "UPDATE local_character_receipts SET receipts_json=@json WHERE character_id=@id";
        command.Parameters.AddWithValue("@json", original);
        Check.Equal(1, await command.ExecuteNonQueryAsync());
        await tx.CommitAsync();
    }

    internal static async Task<byte[]> ReadAsync(MySqlConnection db, long character, CancellationToken token = default)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT receipts_json FROM local_character_receipts WHERE character_id=@id";
        command.Parameters.AddWithValue("@id", character);
        byte[] original = (byte[])(await command.ExecuteScalarAsync(token))!;
        command.CommandText = "SELECT receipts_json FROM local_character_receipt_appends WHERE character_id=@id ORDER BY append_no";
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            byte[] added = rows.GetFieldValue<byte[]>(0);
            int close = Array.LastIndexOf(original, (byte)'}');
            using var parsed = JsonDocument.Parse(original);
            using var output = new MemoryStream();
            output.Write(original.AsSpan(0, close));
            if (parsed.RootElement.EnumerateObject().Any()) output.WriteByte((byte)',');
            output.Write(added.AsSpan(1, added.Length - 2));
            output.Write(original.AsSpan(close));
            original = output.ToArray();
        }
        return original;
    }
}
