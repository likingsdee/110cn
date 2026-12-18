using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Startup reads saved template identities before binding resource catalogs.
    public async Task<ImmutableArray<uint>> ReadOwnedItemTemplateIdsAsync(CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        await using var transaction = await db.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
        var ids = new HashSet<uint>();

        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            // Keep JSON string quotes and other non-integer values visible to strict parsing.
            command.CommandText = """
                SELECT CAST(template_id AS CHAR) FROM local_weapon_assets
                UNION ALL
                SELECT CAST(JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId') AS CHAR)
                FROM local_item_assets
                UNION ALL
                SELECT CAST(JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId') AS CHAR)
                FROM local_shared_material_assets
                """;
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                if (reader.IsDBNull(0) ||
                    !uint.TryParse(reader.GetString(0), NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                    throw new InvalidDataException("Saved asset template identity is invalid.");
                Add(id);
            }
        }

        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"SELECT {MailboxGameplaySql()},mh.payload IS NOT NULL FROM local_entry_characters c {MailHeaderJoin}";
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var profile = JsonSerializer.Deserialize<LocalGameplayProfile>(StrictUtf8.GetString(reader.GetFieldValue<byte[]>(0)), reader.GetBoolean(1) ? MySqlMailboxReadJson.Options : null)
                    ?? throw new InvalidDataException("Saved gameplay aggregate is absent.");
                foreach (var row in profile.ReservedAssets())
                    Add(row.Template.TemplateId);
                foreach (var row in profile.SpecialAssets.Items)
                    Add(row.Template.TemplateId);
            }
        }

        token.ThrowIfCancellationRequested();
        await transaction.CommitAsync(token);
        return ids.Order().ToImmutableArray();

        void Add(uint id)
        {
            if (id is 0 or uint.MaxValue)
                throw new InvalidDataException("Saved asset template identity is invalid.");
            ids.Add(id);
        }
    }
}
