using Microsoft.Data.Sqlite;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Special assets and mail share the character aggregate; this index fences identities across every owner and table.
    private static async Task<(HashSet<Guid> Identities,HashSet<uint> Serials)> ReadGlobalAssetIdentityIndex(
        SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,CancellationToken token)
    {
        var identities=new HashSet<Guid>();var owned=new HashSet<Guid>();var serials=new HashSet<uint>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT instance_id FROM local_weapon_assets UNION ALL SELECT instance_id FROM local_item_assets UNION ALL SELECT instance_id FROM local_shared_material_assets";
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token)){var id=Guid.ParseExact(reader.GetString(0),"N");Identity(id);owned.Add(id);}
        }
        using(var command=db.CreateCommand())
        {
            command.Transaction=tx;command.CommandText="SELECT receipt_grants_json FROM local_fate_exchange_purchases WHERE account='local'";
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var grants=JsonSerializer.Deserialize<LocalAssetGrantResult[]>(reader.GetString(0))
                    ??throw new InvalidDataException("Fate exchange grant history is absent");
                foreach(var grant in grants)if(!owned.Contains(grant.InstanceId))Identity(grant.InstanceId);
            }
        }
        foreach(var character in account.Characters)
        {
            foreach(var reserved in character.Gameplay.ReservedAssets())Identity(reserved.InstanceId);
            LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            foreach(var row in character.Gameplay.SpecialAssets.Items)
            {
                Identity(row.InstanceId);Identity(LocalSpecialAssetsRules.DetailIdentity(row));
                if(row.Pet is {} pet && !serials.Add(pet.NativeSerial))throw new InvalidDataException("Native pet serial is duplicated across characters");
                if(row.Location==3 && (row.Template.MinimumLevel>(row.Template.Kind==LocalSpecialItemKind.Avatar?character.Level+10:character.Level) || (row.Template.UsableJobs&(1<<character.Job))==0))
                    throw new InvalidDataException("Saved special wearer does not meet frozen template requirements");
            }
        }
        foreach(var receipt in account.Characters.SelectMany(c=>c.Gameplay.Mailbox.ClaimTransfers.Values)
            .Where(r=>r.Targets.All(t=>t.InstanceId!=r.Source.InstanceId)))
            Identity(receipt.Source.InstanceId);
        foreach(var import in account.Characters.SelectMany(c=>c.Gameplay.SharedMaterialImports.Values)
            .Where(r=>r.Source.InstanceId!=r.Target))
            Identity(import.Source.InstanceId);
        return(identities,serials);
        void Identity(Guid id)
        {if(id==Guid.Empty || !identities.Add(id))throw new InvalidDataException("Asset or detail identity is empty or duplicated across owners");}
    }
}
