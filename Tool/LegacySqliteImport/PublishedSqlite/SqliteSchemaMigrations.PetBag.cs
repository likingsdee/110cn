using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradePetBagAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        var changes=new List<(long Id,string Before,string After)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT id,gameplay_json FROM local_entry_characters ORDER BY id";
            using var reader=await read.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();string before=reader.GetString(1);
                var root=JsonNode.Parse(before) as JsonObject??throw new InvalidDataException("Pet bag migration requires an object profile");
                if(root["SpecialAssets"]?["Items"] is not JsonArray items)throw new InvalidDataException("Pet bag migration requires the complete special item array");
                bool changed=false;var positions=new HashSet<(byte,ushort)>();
                foreach(var node in items)
                {
                    if(node is not JsonObject item || item["Location"] is not JsonValue listValue || !listValue.TryGetValue(out byte list)
                        || item["Slot"] is not JsonValue slotValue || !slotValue.TryGetValue(out ushort slot))
                        throw new InvalidDataException("Pet bag migration found an invalid saved position");
                    if(list==7)
                    {
                        if(item["Template"]?["Kind"] is not JsonValue kindValue || !kindValue.TryGetValue(out int kind))
                            throw new InvalidDataException("Pet bag migration cannot infer an item kind from its slot");
                        if(kind==1 && slot is >=100 and <=139) { /* Keep existing pets in their valid native slots. */ }
                        else if(kind==2 && slot is >=140 and <=188)
                        {
                            // One-time local compatibility mapping. Do not recreate identities or rewrite cores/details.
                            slot=checked((ushort)(slot+20));item["Slot"]=slot;changed=true;
                        }
                        else throw new InvalidDataException("Pet bag migration found a position outside the legacy kind range");
                    }
                    if(!positions.Add((list,slot)))throw new InvalidDataException("Pet bag migration would overlap saved instances");
                }
                if(changed)changes.Add((reader.GetInt64(0),before,root.ToJsonString()));
            }
        }
        foreach(var row in changes)
        {
            token.ThrowIfCancellationRequested();using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE local_entry_characters SET gameplay_json=$next WHERE id=$id AND gameplay_json=$before";
            update.Parameters.AddWithValue("$next",row.After);update.Parameters.AddWithValue("$id",row.Id);update.Parameters.AddWithValue("$before",row.Before);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Pet bag migration lost its exact source profile");
        }
    }
}
