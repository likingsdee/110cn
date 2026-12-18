namespace Serve100.Protocol;

public static class LocalCommonInventoryPackets
{
    // Matched AF044 N13 clears list45 before loading signed-slot rows. The
    // native rows are 153 bytes, with no capacity/header tail.
    public static byte[] Full45(IReadOnlyList<LocalBagItemView> items)
    {
        if(items.Count>50 || items.Select(row=>row.Slot).Distinct().Count()!=items.Count
            || items.Any(row=>row.Slot>=50 || row.Equipment || row.CountOrQuality is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid common inventory45 complete rows");
        var writer=new PacketWriter(3+153*items.Count).U8(45).U16((ushort)items.Count);
        foreach(var row in items.OrderBy(row=>row.Slot))writer.Raw(LocalAssetsPackets.ItemRow(row));
        return writer.Bytes();
    }
}
