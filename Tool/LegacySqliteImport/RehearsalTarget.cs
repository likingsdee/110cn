using System.Text.Json;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record RehearsalTarget(MySqlConnectionFactory Factory, Guid DatabaseId)
{
    internal static async Task<RehearsalTarget> ReadAsync(string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("The rehearsal target configuration path must be absolute.", nameof(path));
        using var input = File.OpenRead(path);
        try
        {
            using var document = await JsonDocument.ParseAsync(input, cancellationToken: token);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("serverUuid", out var server) || server.ValueKind != JsonValueKind.String ||
                !server.TryGetGuid(out Guid serverUuid) || serverUuid == Guid.Empty ||
                !root.TryGetProperty("databaseId", out var target) || target.ValueKind != JsonValueKind.String ||
                !target.TryGetGuid(out Guid databaseId) || databaseId == Guid.Empty ||
                !root.TryGetProperty("database", out var schema) || schema.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("connectionString", out var connection) || connection.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Rehearsal requires a valid isolated target configuration.");
            return new(new MySqlConnectionFactory(connection.GetString()!, schema.GetString()!, serverUuid), databaseId);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The rehearsal target configuration is malformed.", error);
        }
    }
}
