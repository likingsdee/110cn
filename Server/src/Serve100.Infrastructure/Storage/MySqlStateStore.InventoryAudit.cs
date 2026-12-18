using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private readonly record struct InventorySlotFact(Guid Id,uint Template,uint Count);

    private static async Task RecordInventoryAuditAsync(MySqlConnection db,MySqlTransaction transaction,string account,
        LocalAssetsSnapshot before,LocalAssetsSnapshot after,LocalInventoryAction action,long now,CancellationToken token)
    {
        static Dictionary<(byte Location,ushort Slot),InventorySlotFact> Inventory(LocalAssetsSnapshot assets)
            =>LocalItemRules.All(assets).Where(row=>row.Location is 0 or 2 or 3 or 12 or LocalItemRules.ExtendedPersonalCargoLocation)
                .ToDictionary(row=>(row.Location,row.Slot),row=>new InventorySlotFact(row.InstanceId,row.Template.TemplateId,row.Count));

        var previous=Inventory(before);
        var current=Inventory(after);
        var changed=previous.Keys.Union(current.Keys)
            .Select(slot=>(Slot:slot,Before:previous.GetValueOrDefault(slot),After:current.GetValueOrDefault(slot)))
            .Where(row=>row.Before!=row.After)
            .Select(row=>new
            {
                row.Slot.Location,row.Slot.Slot,
                BeforeUid=row.Before.Count==0?null:row.Before.Id.ToString("N"),BeforeTemplate=row.Before.Template,BeforeCount=row.Before.Count,
                AfterUid=row.After.Count==0?null:row.After.Id.ToString("N"),AfterTemplate=row.After.Template,AfterCount=row.After.Count
            }).ToArray();
        if(changed.Length==0)return;

        using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="""
            INSERT INTO local_inventory_audit
              (account,character_id,revision,action,occurred_at,location,slot,before_uid,before_template,before_count,after_uid,after_template,after_count)
            SELECT @account,@character,@revision,@action,@at,j.location,j.slot,UNHEX(j.before_uid),j.before_template,j.before_count,
                   UNHEX(j.after_uid),j.after_template,j.after_count
            FROM JSON_TABLE(@rows, '$[*]' COLUMNS(
              location TINYINT UNSIGNED PATH '$.Location', slot SMALLINT UNSIGNED PATH '$.Slot',
              before_uid CHAR(32) PATH '$.BeforeUid', before_template INT UNSIGNED PATH '$.BeforeTemplate',
              before_count INT UNSIGNED PATH '$.BeforeCount', after_uid CHAR(32) PATH '$.AfterUid',
              after_template INT UNSIGNED PATH '$.AfterTemplate', after_count INT UNSIGNED PATH '$.AfterCount')) j
            """;
        command.Parameters.AddWithValue("@account",account);
        command.Parameters.AddWithValue("@character",after.CharacterId);
        command.Parameters.AddWithValue("@revision",after.Revision);
        command.Parameters.AddWithValue("@action",action.ToString());
        command.Parameters.AddWithValue("@at",now);
        command.Parameters.AddWithValue("@rows",JsonSerializer.Serialize(changed));
        if(await command.ExecuteNonQueryAsync(token)!=changed.Length)
            throw new InvalidDataException("Inventory audit did not record every committed slot change");
    }
}
