using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private const string FateExchangeTable = "local_fate_exchange_purchases";
    private sealed record FateExchangeGuard(string Name, string Event, string Statement);

    private static readonly FateExchangeGuard[] FateExchangeGuards =
    [
        new("next_fate_exchange_no_update", "UPDATE", "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are immutable'"),
        new("next_fate_exchange_no_delete", "DELETE", "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are permanent'")
    ];

    private static async Task EnsureFateExchangeGuardsAsync(MySqlConnection db, bool createMissing, CancellationToken token)
    {
        var present = await ReadFateExchangeGuardsAsync(db, token);
        if (present.Count == FateExchangeGuards.Length)
            return;
        if (!createMissing)
            throw new InvalidDataException("The MySQL Fate Exchange immutability guards are missing or not visible to maintenance.");

        foreach (var guard in FateExchangeGuards.Where(guard => !present.Contains(guard.Name)))
            await ExecuteAsync(db, $"CREATE TRIGGER `{guard.Name}` BEFORE {guard.Event} ON `{FateExchangeTable}` FOR EACH ROW {guard.Statement}", token);
        if ((await ReadFateExchangeGuardsAsync(db, token)).Count != FateExchangeGuards.Length)
            throw new InvalidDataException("The MySQL Fate Exchange immutability guards could not be verified.");
    }

    private static async Task<HashSet<string>> ReadFateExchangeGuardsAsync(MySqlConnection db, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT TRIGGER_NAME,EVENT_MANIPULATION,EVENT_OBJECT_TABLE,ACTION_ORDER,ACTION_ORIENTATION,ACTION_TIMING,ACTION_STATEMENT
            FROM information_schema.TRIGGERS
            WHERE CAST(TRIGGER_SCHEMA AS BINARY)=CAST(DATABASE() AS BINARY)
              AND (CAST(EVENT_OBJECT_TABLE AS BINARY)=CAST(@table AS BINARY)
                OR CAST(TRIGGER_NAME AS BINARY) IN (_binary'next_fate_exchange_no_update',_binary'next_fate_exchange_no_delete'))
            """;
        command.Parameters.AddWithValue("@table", FateExchangeTable);
        await using var reader = await command.ExecuteReaderAsync(token);
        var present = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(token))
        {
            string name = reader.GetString(0);
            var lookup = AssetIdentityGuards.SingleOrDefault(guard=>guard.Name==name&&guard.Table==FateExchangeTable);
            if(lookup is not null)
            {
                if(reader.GetString(1)!=lookup.Event||reader.GetString(2)!=FateExchangeTable||reader.GetInt32(3)!=1
                    ||reader.GetString(4)!="ROW"||reader.GetString(5)!="AFTER"||reader.GetString(6)!=lookup.Statement)
                    throw new InvalidDataException("The MySQL Fate Exchange identity lookup guard differs from the supported baseline.");
                continue;
            }
            var expected = FateExchangeGuards.SingleOrDefault(guard => guard.Name == name);
            if (expected is null || reader.GetString(1) != expected.Event || reader.GetString(2) != FateExchangeTable ||
                reader.GetInt32(3) != 1 || reader.GetString(4) != "ROW" || reader.GetString(5) != "BEFORE" ||
                reader.GetString(6) != expected.Statement || !present.Add(name))
                throw new InvalidDataException("The MySQL Fate Exchange immutability guard definitions differ from the supported baseline.");
        }
        return present;
    }
}
