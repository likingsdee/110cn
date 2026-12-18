using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Startup prewarming reads persisted template identities only; it does not change ownership or re-evaluate saved attributes.
    public async Task<ImmutableArray<uint>> ReadOwnedItemTemplateIdsAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token);using var tx=db.BeginTransaction(deferred:true);var ids=new HashSet<uint>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT template_id FROM local_weapon_assets WHERE account='local' UNION ALL SELECT json_extract(template_json,'$.TemplateId') FROM local_item_assets WHERE account='local' UNION ALL SELECT json_extract(template_json,'$.TemplateId') FROM local_shared_material_assets WHERE account='local'";
            using var reader=await command.ExecuteReaderAsync(token);while(await reader.ReadAsync(token))Add(checked((uint)reader.GetInt64(0)));
        }
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE account='local'";
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var profile=JsonSerializer.Deserialize<LocalGameplayProfile>(reader.GetString(0))??throw new InvalidDataException("Saved gameplay aggregate is absent");
                foreach(var row in profile.ReservedAssets())Add(row.Template.TemplateId);
                foreach(var row in profile.SpecialAssets.Items)Add(row.Template.TemplateId);
            }
        }
        token.ThrowIfCancellationRequested();tx.Commit();return ids.Order().ToImmutableArray();
        void Add(uint id){if(id is 0 or uint.MaxValue)throw new InvalidDataException("Saved asset template identity is invalid");ids.Add(id);}
    }
}
