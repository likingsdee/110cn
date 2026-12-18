using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeOculusBindingsAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        await ExecuteAsync(db,tx,"ALTER TABLE local_entry_accounts ADD COLUMN oculus_guide_bindings_json TEXT NOT NULL DEFAULT '[]' CHECK(json_valid(oculus_guide_bindings_json));",token);
        var sources=new List<(long Revision,LocalOculusEntryReceipt Entry,string Input)>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT id,revision,receipts_json FROM local_entry_characters ORDER BY id";
            using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                ushort id=checked((ushort)rows.GetInt32(0));long revision=rows.GetInt64(1);
                var receipts=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(rows.GetString(2))
                    ??throw new InvalidDataException("Oculus binding migration has no character receipt aggregate");
                var assets=new LocalAssetsSnapshot(Guid.Empty,0,id,revision,[]){Receipts=receipts};
                _=LocalOculusEntryRules.Read(assets,new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero));
                foreach(var pair in receipts.Where(row=>row.Key.StartsWith("oculus-entry:run:",StringComparison.Ordinal)))
                {
                    var entry=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(pair.Value.Input)
                        ??throw new InvalidDataException("Oculus migration admission is absent");
                    if(entry.Mode==2)sources.Add((pair.Value.Revision,entry,pair.Value.Input));
                }
            }
        }
        // Existing guide admissions count even before this restriction existed.
        // Retain a legacy overflow without evicting anyone or issuing rewards;
        // it only prevents further new bindings until the next weekly period.
        var bindings=sources.OrderBy(row=>row.Revision).ThenBy(row=>row.Entry.CharacterId)
            .DistinctBy(row=>(row.Entry.Week,row.Entry.CharacterId))
            .Select(row=>new LocalOculusGuideBinding(row.Entry.Week,row.Entry.CharacterId,row.Input,true)).ToImmutableArray();
        LocalOculusGuideBindingRules.Validate(bindings);
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="UPDATE local_entry_accounts SET oculus_guide_bindings_json=$bindings WHERE account='local'";
        update.Parameters.AddWithValue("$bindings",JsonSerializer.Serialize(bindings));await update.ExecuteNonQueryAsync(token);
    }
}
