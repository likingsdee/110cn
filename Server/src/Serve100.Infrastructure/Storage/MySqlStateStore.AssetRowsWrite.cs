using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private const string WeaponAssetTable = "local_weapon_assets";
    private const string ItemAssetTable = "local_item_assets";
    private const string SharedMaterialAssetTable = "local_shared_material_assets";

    private static async Task SaveAssetRows(MySqlConnection db, MySqlTransaction transaction,
        LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token, string accountName)
    {
        var previous = LocalItemRules.All(before).ToDictionary(row => row.InstanceId);
        var after = LocalItemRules.All(next).ToDictionary(row => row.InstanceId);
        var existingKeys = new Dictionary<Guid, byte[]>();
        int temporarySlot = 0;
        using var batch = new LocalWriteBatch(db, transaction);

        var changedPrevious = new List<(LocalItemAsset Row, LocalItemAsset? Target, string Table)>();
        foreach (var row in previous.Values)
        {
            var target = after.GetValueOrDefault(row.InstanceId);
            if (target is not null && LocalItemRules.Same(row, target))
                continue;
            changedPrevious.Add((row, target, AssetRowTable(row)));
        }

        // Batch-lock and read existing row keys per table (1 roundtrip/table instead of N serial SELECTs).
        var lockedKeys = changedPrevious.Count > 1
            ? await ReadAssetRowKeysBatchAsync(db, transaction, before.CharacterId, changedPrevious, token, accountName)
            : null;

        foreach (var (row, target, table) in changedPrevious)
        {
            // The migrated VARBINARY key can retain mixed-case ASCII. Read it by
            // the old position and check the decoded identity before changing it.
            byte[] key = lockedKeys is not null
                ? lockedKeys[row.InstanceId]
                : await ReadAssetRowKey(db, transaction, before.CharacterId, table, row, token, accountName);
            if (target is not null)
                existingKeys.Add(row.InstanceId, key);

            if (target is null || table != AssetRowTable(target))
            {
                using var remove = db.CreateCommand();
                remove.Transaction = transaction;
                remove.Parameters.AddWithValue("@account", accountName);
                remove.CommandText = $"DELETE FROM {table} WHERE account=@account AND instance_id=@uid";
                remove.Parameters.AddWithValue("@uid", key);
                await batch.AddAsync(remove, token);
            }
            else if (row.Location != target.Location || row.Slot != target.Slot)
            {
                if (table == SharedMaterialAssetTable)
                    throw new InvalidDataException("Shared material template cannot change its fixed slot");
                // Move all changed positions aside before filling any destination.
                // A slot swap retains the rows and their UIDs in the same transaction.
                using var stage = db.CreateCommand();
                stage.Transaction = transaction;
                stage.Parameters.AddWithValue("@account", accountName);
                stage.CommandText = $"UPDATE {table} SET location=255,slot=@slot WHERE account=@account AND instance_id=@uid";
                stage.Parameters.AddWithValue("@slot", checked((ushort)temporarySlot++));
                stage.Parameters.AddWithValue("@uid", key);
                await batch.AddAsync(stage, token);
            }
        }

        // Complete every delete / temporary slot move before any destination
        // is filled, including when a swap crosses a wire-batch boundary.
        await batch.FlushAsync(token);

        foreach (var row in after.Values)
        {
            var old = previous.GetValueOrDefault(row.InstanceId);
            if (old is not null && LocalItemRules.Same(row, old))
                continue;

            string table = AssetRowTable(row);
            byte[] key = existingKeys.GetValueOrDefault(row.InstanceId) ?? StrictUtf8.GetBytes(row.InstanceId.ToString("N"));
            using var command = AssetRowWriteCommand(db, transaction, next.CharacterId, table, row, key,
                old is not null && AssetRowTable(old) == table, accountName);
            await batch.AddAsync(command, token);
        }
        await batch.FlushAsync(token);
    }

    private static string AssetRowTable(LocalItemAsset row) => LocalSharedMaterialRules.IsShared(row)
        ? SharedMaterialAssetTable
        : row.Template.Kind == LocalItemKind.Weapon ? WeaponAssetTable : ItemAssetTable;

    private static async Task<Dictionary<Guid, byte[]>> ReadAssetRowKeysBatchAsync(MySqlConnection db, MySqlTransaction transaction,
        ushort characterId, List<(LocalItemAsset Row, LocalItemAsset? Target, string Table)> rows, CancellationToken token, string accountName)
    {
        var keys = new Dictionary<Guid, byte[]>(rows.Count);
        using var batch = new MySqlBatch(db, transaction);
        foreach (var (row, _, table) in rows)
        {
            var command = new MySqlBatchCommand();
            command.Parameters.AddWithValue("@account", accountName);
            command.Parameters.AddWithValue("@slot", row.Slot);
            if (table == SharedMaterialAssetTable)
            {
                command.CommandText = $"SELECT instance_id FROM {table} WHERE account=@account AND slot=@slot FOR UPDATE";
            }
            else
            {
                bool sharedOwner = LocalItemRules.SharedLocation(row.Location);
                string position = sharedOwner ? "account_slot=@slot AND character_id IS NULL" : "slot=@slot AND character_id=@owner";
                command.CommandText = $"SELECT instance_id FROM {table} WHERE account=@account AND location=@location AND {position} FOR UPDATE";
                command.Parameters.AddWithValue("@location", row.Location);
                if (!sharedOwner)
                    command.Parameters.AddWithValue("@owner", characterId);
            }
            batch.BatchCommands.Add(command);
        }
        await using var reader = await batch.ExecuteReaderAsync(token);
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0 && !await reader.NextResultAsync(token))
                throw new LocalEntryLeaseException();
            if (!await reader.ReadAsync(token) || reader.IsDBNull(0)
                || reader.GetValue(0) is not byte[] key
                || !Guid.TryParseExact(StrictUtf8.GetString(key), "N", out var id) || id != rows[i].Row.InstanceId)
                throw new LocalEntryLeaseException();
            keys.Add(rows[i].Row.InstanceId, key);
        }
        return keys;
    }

    private static async Task<byte[]> ReadAssetRowKey(MySqlConnection db, MySqlTransaction transaction,
        ushort characterId, string table, LocalItemAsset row, CancellationToken token, string accountName)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", accountName);
        command.Parameters.AddWithValue("@slot", row.Slot);
        if (table == SharedMaterialAssetTable)
        {
            command.CommandText = $"SELECT instance_id FROM {table} WHERE account=@account AND slot=@slot FOR UPDATE";
        }
        else
        {
            bool sharedOwner = LocalItemRules.SharedLocation(row.Location);
            string position = sharedOwner ? "account_slot=@slot AND character_id IS NULL" : "slot=@slot AND character_id=@owner";
            command.CommandText = $"SELECT instance_id FROM {table} WHERE account=@account AND location=@location AND {position} FOR UPDATE";
            command.Parameters.AddWithValue("@location", row.Location);
            if (!sharedOwner)
                command.Parameters.AddWithValue("@owner", characterId);
        }
        if (await command.ExecuteScalarAsync(token) is not byte[] key
            || !Guid.TryParseExact(StrictUtf8.GetString(key), "N", out var id) || id != row.InstanceId)
            throw new LocalEntryLeaseException();
        return key;
    }

    private static MySqlCommand AssetRowWriteCommand(MySqlConnection db, MySqlTransaction transaction, ushort characterId,
        string table, LocalItemAsset row, byte[] key, bool update, string accountName)
    {
        bool weapon = table == WeaponAssetTable, shared = table == SharedMaterialAssetTable;
        var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", accountName);
        command.CommandText = shared
            ? update ? """
                UPDATE local_shared_material_assets SET template_json=@templateJson,count=@count,slot=@slot,
                    attributes_json=@attributes,raw119=@raw,detail=@detail WHERE account=@account AND instance_id=@uid
                """ : """
                INSERT INTO local_shared_material_assets(account,instance_id,template_json,count,slot,attributes_json,raw119,detail)
                VALUES(@account,@uid,@templateJson,@count,@slot,@attributes,@raw,@detail)
                """
            : weapon
            ? update ? """
                UPDATE local_weapon_assets SET character_id=@owner,template_id=@template,quality_seed=@quality,durability=@durability,
                    maximum_durability=@maximum,minimum_level=@level,usable_jobs=@jobs,resource_hash=@hash,location=@location,
                    slot=@slot,raw119=@raw,attributes_json=@attributes,detail=@detail,weapon_qualification_json=@qualification
                WHERE account=@account AND instance_id=@uid
                """ : """
                INSERT INTO local_weapon_assets(account,character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json)
                VALUES(@account,@owner,@uid,@template,@quality,@durability,@maximum,@level,@jobs,@hash,@location,@slot,@raw,@attributes,@detail,@qualification)
                """
            : update ? """
                UPDATE local_item_assets SET character_id=@owner,template_json=@templateJson,count=@count,location=@location,slot=@slot,
                    attributes_json=@attributes,raw119=@raw,detail=@detail WHERE account=@account AND instance_id=@uid
                """ : """
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(@account,@owner,@uid,@templateJson,@count,@location,@slot,@attributes,@raw,@detail)
                """;

        command.Parameters.AddWithValue("@uid", key);
        command.Parameters.AddWithValue("@slot", row.Slot);
        command.Parameters.AddWithValue("@raw", row.Raw119.ToArray());
        command.Parameters.AddWithValue("@detail", row.Detail.ToArray());
        if (!shared)
        {
            command.Parameters.AddWithValue("@owner", LocalItemRules.SharedLocation(row.Location) ? DBNull.Value : characterId);
            command.Parameters.AddWithValue("@location", row.Location);
        }
        if (weapon)
        {
            var frozen = LocalItemRules.ToWeapon(row).FrozenTemplate;
            byte[] attributesJson;
            if (frozen is null)
            {
                attributesJson = JsonSerializer.SerializeToUtf8Bytes(row.Attributes);
            }
            else
            {
                var attributes = JsonSerializer.SerializeToNode(row.Attributes)!.AsObject();
                attributes["FrozenWeaponTemplate"] = JsonSerializer.SerializeToNode(frozen);
                attributesJson = JsonSerializer.SerializeToUtf8Bytes(attributes);
            }
            command.Parameters.AddWithValue("@attributes", attributesJson);
            command.Parameters.AddWithValue("@template", row.Template.TemplateId);
            command.Parameters.AddWithValue("@quality", row.Attributes.QualitySeed);
            command.Parameters.AddWithValue("@durability", row.Attributes.Durability);
            command.Parameters.AddWithValue("@maximum", row.Template.MaximumDurability);
            command.Parameters.AddWithValue("@level", row.Template.MinimumLevel);
            command.Parameters.AddWithValue("@jobs", row.Template.UsableJobs);
            command.Parameters.AddWithValue("@hash", StrictUtf8.GetBytes(row.Template.ResourceHash));
            command.Parameters.AddWithValue("@qualification", row.Template.WeaponQualification.Verified
                ? JsonSerializer.SerializeToUtf8Bytes(row.Template.WeaponQualification) : "null"u8.ToArray());
        }
        else
        {
            command.Parameters.AddWithValue("@attributes", JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
            command.Parameters.AddWithValue("@templateJson", JsonSerializer.SerializeToUtf8Bytes(row.Template));
            command.Parameters.AddWithValue("@count", row.Count);
        }
        return command;
    }
}
