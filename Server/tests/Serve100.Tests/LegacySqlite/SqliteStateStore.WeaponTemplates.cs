using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private const string FrozenWeaponTemplateProperty="FrozenWeaponTemplate";
    private static string SerializeWeaponAttributes(LocalItemAsset row)
    {
        var template=LocalItemRules.ToWeapon(row).FrozenTemplate;
        if(template is null)return JsonSerializer.Serialize(row.Attributes);
        var json=JsonSerializer.SerializeToNode(row.Attributes)!.AsObject();
        json[FrozenWeaponTemplateProperty]=JsonSerializer.SerializeToNode(template);return json.ToJsonString();
    }
    private LocalItemTemplate? ReadFrozenWeaponTemplate(string json)
    {
        using var document=JsonDocument.Parse(json);
        if(document.RootElement.ValueKind==JsonValueKind.Null)return null;
        if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Saved weapon attributes are not an object");
        if(!document.RootElement.TryGetProperty(FrozenWeaponTemplateProperty,out var template))return null;
        return RestoreWeaponTemplate(template.Deserialize<LocalItemTemplate>()??throw new InvalidDataException("Saved frozen weapon template is absent"));
    }
}
