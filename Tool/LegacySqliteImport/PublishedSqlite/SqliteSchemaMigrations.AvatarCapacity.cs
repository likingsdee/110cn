using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeAvatarCapacityAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        var rows=new List<(long Id,string Before,string After)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT id,gameplay_json FROM local_entry_characters ORDER BY id";
            using var reader=await read.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();string before=reader.GetString(1);
                JsonObject root;
                try{root=JsonNode.Parse(before) as JsonObject??throw new InvalidDataException("Avatar capacity requires an object gameplay profile");}
                catch(JsonException ex){throw new InvalidDataException("Avatar capacity cannot migrate malformed gameplay JSON",ex);}
                bool changed=false;JsonObject special;
                if(!root.TryGetPropertyValue("SpecialAssets",out var value))
                {
                    special=new JsonObject{["Items"]=new JsonArray(),["TownDisplay"]=false};root.Add("SpecialAssets",special);changed=true;
                }
                else special=value as JsonObject??throw new InvalidDataException("Avatar capacity cannot replace an invalid special-assets owner");
                ushort expansion;
                if(!special.TryGetPropertyValue("AvatarExpansion",out var existing))
                {
                    // Local legacy compatibility policy: preserve the historical210 available slots
                    // by rounding up once to native216. This is not a claimed historical purchase.
                    expansion=96;special.Add("AvatarExpansion",expansion);changed=true;
                }
                else if(existing is not JsonValue number || !number.TryGetValue(out expansion) || expansion>360 || expansion%8!=0)
                    throw new InvalidDataException("Saved avatar capacity is outside the native stages");
                if(special["Items"] is not JsonArray items)throw new InvalidDataException("Avatar capacity requires the existing complete item array");
                foreach(var node in items)
                {
                    if(node is not JsonObject item || item["Location"] is not JsonValue location || !location.TryGetValue(out byte list)
                        || item["Slot"] is not JsonValue slotValue || !slotValue.TryGetValue(out ushort slot))
                        throw new InvalidDataException("Avatar capacity cannot migrate an invalid saved item position");
                    if(list==1 && slot>=120+expansion)throw new InvalidDataException("Avatar capacity would hide a saved avatar slot");
                }
                rows.Add((reader.GetInt64(0),before,changed?root.ToJsonString():before));
            }
        }
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();if(row.Before==row.After)continue;
            using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE local_entry_characters SET gameplay_json=$next WHERE id=$id AND gameplay_json=$before";
            update.Parameters.AddWithValue("$next",row.After);update.Parameters.AddWithValue("$id",row.Id);update.Parameters.AddWithValue("$before",row.Before);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Avatar capacity migration lost its exact source profile");
        }
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();using var verify=db.CreateCommand();verify.Transaction=tx;
            verify.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";verify.Parameters.AddWithValue("$id",row.Id);
            if(await verify.ExecuteScalarAsync(token) is not string saved || saved!=row.After)
                throw new InvalidDataException("Avatar capacity migration changed unrelated saved profile facts");
        }
    }
}
