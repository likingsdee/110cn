using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalWeiyangProjection
{
    internal static bool HasWorn(LocalAssetsSnapshot assets)=>assets.Items.Any(LocalWeiyangAssetRules.Worn);
    internal static LocalCharacterView Decorate(LocalCharacterView actor,LocalAssetsSnapshot assets)=>actor with
    {
        WeiyangWorn=assets.Items.Where(LocalWeiyangAssetRules.Worn).OrderBy(row=>row.Slot)
            .Select(row=>new LocalWeiyangWornView(checked((byte)row.Slot),row.Template.TemplateId,
                OddRow(row).Raw.AsSpan(128,16).ToArray())).ToArray()
    };
    internal static byte[] OddInventory(LocalAssetsSnapshot assets)=>LocalWeiyangPackets.ItemRows(LocalWeiyangAssetRules.OddInventory,
        assets.Items.Where(row=>row.Location==LocalWeiyangAssetRules.OddInventory).OrderBy(row=>row.Slot).Select(OddRow).ToArray());
    internal static LocalWeiyangItemRow OddRow(LocalItemAsset row)
    {
        if(row.InstanceId==Guid.Empty||row.Template.Kind!=LocalItemKind.WeiyangOdd||row.Attributes.WeiyangOdd is not {} state)
            throw new ProtocolException("Odd projection requires its committed complete instance");
        LocalWeiyangAssetRules.ValidateState(row);
        var options=new[]{state.First,state.Second,state.Third,state.Fourth};
        byte[] prefix=LocalAssetsPackets.ItemPrefix(LocalAssetsModule.ItemView(row));
        byte[] raw=LocalWeiyangPackets.FreshOddRaw(prefix,options.Select(o=>o?.TypeId??0).ToArray(),
            options.Select(o=>unchecked((byte)(o?.Value??0))).ToArray());
        return new(ImmutableArray.Create(raw));
    }
    internal static byte[] CompassInventory(LocalAssetsSnapshot assets)=>LocalWeiyangPackets.ItemRows(LocalWeiyangAssetRules.CompassInventory,
        assets.Items.Where(row=>row.Location==LocalWeiyangAssetRules.CompassInventory).OrderBy(row=>row.Slot).Select(CompassRow).ToArray());
    internal static LocalWeiyangItemRow CompassRow(LocalItemAsset row)
    {
        if(row.InstanceId==Guid.Empty||row.Template.Kind!=LocalItemKind.WeiyangCompass||row.Attributes.WeiyangCompass is not {} state)
            throw new ProtocolException("Compass projection requires its committed complete instance");
        LocalWeiyangAssetRules.ValidateState(row);
        byte[] prefix=LocalAssetsPackets.ItemPrefix(LocalAssetsModule.ItemView(row));
        byte[] raw=LocalWeiyangPackets.FreshCompassRaw(prefix,state.BuffIds().AsSpan(),state.Native8,state.NormalMonsterCount,state.Native10,state.Native12,row.Attributes.TradeState?.Completed??0);
        return new(ImmutableArray.Create(raw));
    }
}
