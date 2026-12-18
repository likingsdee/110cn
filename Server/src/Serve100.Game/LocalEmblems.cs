using System.Collections.Immutable;

namespace Serve100.Game;

// Native100 emblem-page capacity is a fixed72, independent of ordinary bag expansion.
public static partial class LocalEmblemRules
{
    // The PVF reserves bag slots289..360 exclusively for avatar emblems. Colour and
    // grade come from each item's [avatar emblem target type], never from its id range.
    public static bool IsEmblem(LocalItemTemplate template)=>template.Kind==LocalItemKind.Stackable
        &&template.FirstBagSlot==289&&template.LastBagSlot==360;
    public static bool Matches(ushort socketType,int emblemColors)=>(socketType&emblemColors)!=0;
    // A socketed item changes only the native socket block: count at[60], emblems at[61..68].
    public static bool SameExceptEquipmentSockets(LocalItemAsset a,LocalItemAsset b)=>a.InstanceId==b.InstanceId
        &&a.Template==b.Template&&a.Count==b.Count&&a.Location==b.Location&&a.Slot==b.Slot&&a.Attributes==b.Attributes
        &&LocalItemRules.Bytes(a.Detail,b.Detail)&&a.Raw119.Length==119&&b.Raw119.Length==119
        &&a.Raw119.AsSpan(0,60).SequenceEqual(b.Raw119.AsSpan(0,60))
        &&a.Raw119.AsSpan()[69..].SequenceEqual(b.Raw119.AsSpan()[69..]);
}
