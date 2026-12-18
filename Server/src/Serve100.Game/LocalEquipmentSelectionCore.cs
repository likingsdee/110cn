namespace Serve100.Game;

// These four native ability lanes live outside inventory119. Keep their saved
// semantics separate from the opaque core; Protocol owns the wire projection.
public sealed record LocalEquipmentSelectionState(byte First,byte Second,byte Third,byte Fourth,string SourceHash);

public static class LocalEquipmentSelectionCore
{
    public static void Validate(LocalItemAsset row)
    {
        if(row.Attributes.Selection is not {} state)return;
        if((row.Template.Kind!=LocalItemKind.Weapon
                && (row.Template.Kind!=LocalItemKind.Equipment || !row.Template.WornSlotIsNative))
            || row.Template.MinimumLevel!=100
            || state.SourceHash is not {Length:64} || !state.SourceHash.All(Uri.IsHexDigit)
            || state.SourceHash!=row.Template.ResourceHash
            || row.Raw119.IsDefault || row.Raw119.Length!=119 || row.Detail.IsDefault || row.Detail.Length is not (0 or 5)
            || (state.First|state.Second|state.Third|state.Fourth)==0)
            throw new InvalidDataException("Equipment selection lacks its complete level100 source or saved native ability lanes");
    }

    public static LocalItemAsset WithState(LocalItemAsset row,LocalEquipmentSelectionState? state)
    {
        Validate(row);
        var changed=row with {Attributes=row.Attributes with {Selection=state}};
        Validate(changed);return changed;
    }

    public static LocalItemAsset WithoutState(LocalItemAsset row)
    {
        Validate(row);
        return row.Attributes.Selection is null?row:row with {Attributes=row.Attributes with {Selection=null}};
    }
}
