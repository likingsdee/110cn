using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalRuneAssetsPackets
{
    public static byte[] Opened(ushort sourceSlot,LocalSpecialItemView reward)
    {
        if(!LocalItemUsePackets.ConsumableSlot(sourceSlot))throw new ProtocolException("Talisman source is outside the consumable bag");
        _=Bag([reward]);
        // ACK27 reads the complete153B core directly (no legacy119 shim here).
        return new PacketWriter(160).U8(1).U16(sourceSlot).Raw(LocalSpecialAssetsPackets.Core(reward))
            .U32(0).Bytes();
    }
    // Native list46 has329 physical endpoints;320..328 are embedded worn runes.
    // N13 has no capacity field. Camp bytes remain in the native153B item core.
    public static byte[] Bag(IReadOnlyList<LocalSpecialItemView> items)
    {
        if(items.Count>329 || items.Any(r=>r.Slot>328 || r.Slot>=320&&!r.RuneStone || !Complete(r))
            ||items.Select(r=>r.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Talisman inventory requires complete distinct native list46 rows");
        var writer=new PacketWriter(3+items.Count*153).U8(46).U16(checked((ushort)items.Count));
        foreach(var row in items.OrderBy(r=>r.Slot))writer.Raw(LocalSpecialAssetsPackets.Core(row));
        return writer.Bytes();
    }
    // NOTI14 replaces only one list46 object. Reroll leaves every other talisman
    // and socket unchanged, so a complete NOTI13 would needlessly recreate them.
    public static byte[] BagUpdate(LocalSpecialItemView item)
    {
        if(item.Slot>319 || (item.Slot<80)==item.RuneStone || !Complete(item))
            throw new ProtocolException("Talisman inventory update requires one complete bag row");
        return new PacketWriter(156).U8(46).U16(1).Raw(LocalSpecialAssetsPackets.Core(item)).Bytes();
    }
    public static byte[] Worn(IReadOnlyList<LocalSpecialItemView> items)
    {
        if(items.Count>3||items.Any(r=>r.Slot is <34 or >36||r.RuneStone||!Complete(r))
            ||items.Select(r=>r.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Talisman worn update requires complete distinct native slots34..36");
        var writer=new PacketWriter(3+3*153).U8(3).U16(3);
        for(ushort slot=34;slot<=36;slot++)
        {
            if(items.SingleOrDefault(r=>r.Slot==slot) is {} row)writer.Raw(LocalSpecialAssetsPackets.Core(row));
            else
            {
                var empty=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(empty,slot);
                BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);writer.Raw(empty);
            }
        }
        return writer.Bytes();
    }
    private static bool Complete(LocalSpecialItemView row)=>row.Avatar is null&&row.Pet is null
        &&row.Core153.Length==153&&(row.RuneStone?row.QualitySeed==1:row.Core153.Skip(114).Take(3).All(c=>c is >=1 and <=5));
}
