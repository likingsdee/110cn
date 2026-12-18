using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record Client110WeiyangCompassFusionRequest(
    LocalWeiyangItemReference Source,
    int MaterialSlot,
    int MaterialInventoryType) : LocalWeiyangRequest;

public sealed record Client110WeiyangCompassFundingRequest(int FundingPrice) : LocalWeiyangRequest;

/// <summary>
/// Native 110CN Weiyang (Channel 69) wire packet encoders verified against unpacked 110CN DNF.exe:
/// - ParseItem188 @ 0x4479160: +0x78 trade/seal byte and +0x80 16B jade/compass attribute block match 100-cap 153B verbatim,
///   extended to 188B (0xBC) with 35 trailing zero bytes.
/// - N13 @ 0x3fdda00 (list=47 jade bag including worn slot 200 / virtual worn slots 201..208; list=48 compass bag):
///   U8(list) + U16(count) + count * 188B (no capacity header, no trailing byte).
/// - N14 @ 0x3fed210 (list=47/48 incremental update &amp; clear): U8(list) + U16(count) + count * 188B (template=0xFFFFFFFF deletes slot).
/// - N1927 @ 0x1ba7020: clear=[1] (1B); preview=[0] + 188B (189B).
/// - N1926 @ 0x1ba7160: active compass dungeon info (18B, identical to 100-cap).
/// - C1823 @ 0x174f3c0: 29B (13B pad + i32 sourceSlot + u32 sourceTemplateId + i32 materialSlot + i32 materialInventoryType).
/// - C1891 @ 0x1bcdd10: 17B (13B pad + i32 fundingPrice); ACK1891 @ 0x1ba6380: [1] (0B extra); N2051 @ 0x1ba6fb0: 8B (i16 memberIdx + u16 pad + i32 price).
/// </summary>
public static class Client110WeiyangPackets
{
    public const byte OddInventory = 47;
    public const byte CompassInventory = 48;
    public const ushort RealWearSlot = 200;
    public const ushort VirtualWearFirstSlot = 201;
    public const ushort VirtualWearLastSlot = 208;

    public const int LegacyItemRowBytes = Client110AssetsPackets.LegacyItemRowBytes; // 153
    public const int ItemRowBytes = Client110AssetsPackets.ItemRowBytes;             // 188 (0xBC)
    public const int ExtensionZeroBytes = Client110AssetsPackets.ExtensionZeroBytes; // 35
    public const int EnterableCompassBytes = 1 + ItemRowBytes;                       // 189
    public const int ActiveTicketBytes = 18;
    public const int CompassFusionBytes = 29;
    public const int CompassFundingBytes = 17;
    public const int CompassFundingPriceBytes = 8;

    public const ushort CompassFundingCommand = 1891;
    public const ushort DungeonInfoNotification = LocalWeiyangPackets.DungeonInfoNotification;           // 1926
    public const ushort EnterableCompassNotification = LocalWeiyangPackets.EnterableCompassNotification; // 1927
    public const ushort CompassFundingPriceNotification = 2051;

    /// <summary>
    /// Decodes 110CN C1823 compass fusion request (29B native, also tolerates 25B legacy layout defaulting inventoryType to 47).
    /// </summary>
    public static Client110WeiyangCompassFusionRequest ReadCompassFusion(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (CompassFusionBytes or 25))
            throw new ProtocolException($"110CN Weiyang compass fusion requires {CompassFusionBytes}B (or 25B legacy) body");
        var prefix = ImmutableArray.Create(body[..13].ToArray());
        var full = ImmutableArray.Create(body.ToArray());
        var r = new PacketReader(body[13..]);
        var source = new LocalWeiyangItemReference(r.I32(), r.U32());
        int materialSlot = r.I32();
        int materialInventoryType = body.Length == CompassFusionBytes ? r.I32() : OddInventory;
        return new Client110WeiyangCompassFusionRequest(source, materialSlot, materialInventoryType)
        {
            NativePrefix = prefix,
            Body = full
        };
    }

    /// <summary>
    /// Decodes 110CN C1891 compass party funding request (17B: 13B header pad + i32 fundingPrice).
    /// </summary>
    public static Client110WeiyangCompassFundingRequest ReadCompassFunding(ReadOnlySpan<byte> body)
    {
        if (body.Length != CompassFundingBytes)
            throw new ProtocolException($"110CN Weiyang compass funding requires {CompassFundingBytes}B body");
        var prefix = ImmutableArray.Create(body[..13].ToArray());
        var full = ImmutableArray.Create(body.ToArray());
        var r = new PacketReader(body[13..]);
        return new Client110WeiyangCompassFundingRequest(r.I32())
        {
            NativePrefix = prefix,
            Body = full
        };
    }

    /// <summary>
    /// Builds 110CN ACK1891 success payload (1B [1], 0B extra payload per 0x1ba6380).
    /// </summary>
    public static byte[] CompassFundingAcknowledged() => [1];

    /// <summary>
    /// Builds 110CN N2051 compass party funding price notification (8B: i16 memberIdx + u16(0) + i32 fundingPrice per 0x1ba6fb0).
    /// </summary>
    public static byte[] CompassFundingPrice(short partyMemberIndex, int fundingPrice)
    {
        if (partyMemberIndex is < 0 or > 3 || fundingPrice < 0)
            throw new ProtocolException("110CN compass funding price requires party slot 0..3 and non-negative price");
        return new PacketWriter(CompassFundingPriceBytes)
            .U16(unchecked((ushort)partyMemberIndex))
            .U16(0)
            .I32(fundingPrice)
            .Bytes();
    }

    /// <summary>
    /// Expands a complete 153B Weiyang row (or 153B delete sentinel) to the 110CN 188B layout,
    /// preserving +0x78 trade/seal fields and +0x80 16B attribute block verbatim and zero-filling [153..188).
    /// </summary>
    public static byte[] ExpandItemRow(ReadOnlySpan<byte> raw153)
    {
        if (raw153.Length != LegacyItemRowBytes)
            throw new ProtocolException($"110CN Weiyang item row requires the complete {LegacyItemRowBytes}B core");
        uint template = BinaryPrimitives.ReadUInt32LittleEndian(raw153[2..]);
        if (template == 0)
            throw new ProtocolException("110CN Weiyang row requires a template ID or delete sentinel");
        return Client110AssetsPackets.ExpandItemRow(raw153);
    }

    /// <summary>
    /// Builds a 110CN 188B slot-delete sentinel row (slot + 0xFFFFFFFF + 182 zero bytes).
    /// </summary>
    public static byte[] EmptyDeleteRow(ushort slot)
        => Client110AssetsPackets.EmptyDeleteRow(slot);

    /// <summary>
    /// Builds 110CN N13 full container snapshot for Weiyang list=47 (jade, preserving worn slot 200 and 201..208)
    /// or list=48 (compass): U8(list) + U16(count) + count * 188B.
    /// </summary>
    public static byte[] Inventory(byte inventory, IReadOnlyList<LocalWeiyangItemRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (inventory is not (OddInventory or CompassInventory) || rows.Count > ushort.MaxValue)
            throw new ProtocolException("Invalid 110CN Weiyang inventory list or row count");

        var seenSlots = new HashSet<ushort>(rows.Count);
        var writer = new PacketWriter(3 + rows.Count * ItemRowBytes)
            .U8(inventory)
            .U16((ushort)rows.Count);

        foreach (var row in rows)
        {
            if (row is null || row.Raw.IsDefault)
                throw new ProtocolException("110CN Weiyang inventory contains a null row");
            ReadOnlySpan<byte> raw = row.Raw.AsSpan();
            if (raw.Length != LegacyItemRowBytes)
                throw new ProtocolException($"110CN Weiyang inventory row requires the complete {LegacyItemRowBytes}B core");
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(raw);
            uint template = BinaryPrimitives.ReadUInt32LittleEndian(raw[2..]);
            if (template is 0 or uint.MaxValue)
                throw new ProtocolException("110CN Weiyang N13 inventory requires non-sentinel templates");
            if (!seenSlots.Add(slot))
                throw new ProtocolException("110CN Weiyang N13 inventory contains duplicate slots");
            writer.Raw(Client110AssetsPackets.ExpandItemRow(raw));
        }

        return writer.Bytes();
    }

    /// <summary>
    /// Builds 110CN N14 incremental update / clear packet for Weiyang list=47 or list=48:
    /// U8(list) + U16(count) + count * 188B (accepting both live rows and 0xFFFFFFFF clear sentinels).
    /// </summary>
    public static byte[] ItemRows(byte inventory, IReadOnlyList<LocalWeiyangItemRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (inventory is not (OddInventory or CompassInventory) || rows.Count > ushort.MaxValue)
            throw new ProtocolException("Invalid 110CN Weiyang inventory list or delta row count");

        var writer = new PacketWriter(3 + rows.Count * ItemRowBytes)
            .U8(inventory)
            .U16((ushort)rows.Count);

        foreach (var row in rows)
        {
            if (row is null || row.Raw.IsDefault)
                throw new ProtocolException("110CN Weiyang delta contains a null row");
            writer.Raw(ExpandItemRow(row.Raw.AsSpan()));
        }

        return writer.Bytes();
    }

    /// <summary>
    /// Builds a 110CN N14 single-slot clear packet (3 + 188 = 191B) for list=47 or list=48.
    /// </summary>
    public static byte[] ClearSlot(byte inventory, ushort slot)
        => ClearSlots(inventory, [slot]);

    /// <summary>
    /// Builds a 110CN N14 multi-slot clear packet (3 + count * 188B) for list=47 or list=48.
    /// </summary>
    public static byte[] ClearSlots(byte inventory, IReadOnlyList<ushort> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (inventory is not (OddInventory or CompassInventory) || slots.Count > ushort.MaxValue)
            throw new ProtocolException("Invalid 110CN Weiyang inventory list or clear slot count");
        if (slots.Distinct().Count() != slots.Count)
            throw new ProtocolException("110CN Weiyang clear slots must be distinct");

        var writer = new PacketWriter(3 + slots.Count * ItemRowBytes)
            .U8(inventory)
            .U16((ushort)slots.Count);

        foreach (ushort slot in slots.Order())
            writer.Raw(EmptyDeleteRow(slot));

        return writer.Bytes();
    }

    /// <summary>
    /// Builds 110CN N1927 compass preview notification: [0] + 188B item row = 189B.
    /// </summary>
    public static byte[] EnterableCompass(ReadOnlySpan<byte> raw153)
    {
        if (raw153.Length != LegacyItemRowBytes)
            throw new ProtocolException($"110CN Weiyang compass preview requires the native {LegacyItemRowBytes}B item raw");
        uint template = BinaryPrimitives.ReadUInt32LittleEndian(raw153[2..]);
        if (template is 0 or uint.MaxValue)
            throw new ProtocolException("110CN Weiyang compass preview requires a non-sentinel template");
        return new PacketWriter(EnterableCompassBytes)
            .U8(0)
            .Raw(Client110AssetsPackets.ExpandItemRow(raw153))
            .Bytes();
    }

    /// <summary>
    /// Builds 110CN N1927 compass preview clear notification: [1] (1B).
    /// </summary>
    public static byte[] EnterableCompassCleared()
        => LocalWeiyangPackets.EnterableCompassCleared();

    /// <summary>
    /// Builds 110CN N1926 active Weiyang ticket/dungeon info notification (18B, identical to 100-cap).
    /// </summary>
    public static byte[] ActiveTicket(LocalWeiyangDungeonInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return LocalWeiyangPackets.DungeonInfo(info);
    }

    /// <summary>
    /// Builds 110CN N14 (list=0) ordinary bag incremental update with optional gold/coin wallet rows,
    /// material item updates and deleted slots, strictly using 188B rows.
    /// </summary>
    public static byte[] OrdinaryBagDelta(
        uint? gold,
        IReadOnlyList<LocalBagItemView> updates,
        IReadOnlyList<ushort>? clearedSlots = null,
        uint? coin = null)
    {
        ArgumentNullException.ThrowIfNull(updates);
        IReadOnlyList<ushort> cleared = clearedSlots ?? [];

        if (updates.Count + cleared.Count > 370
            || updates.Any(x => x is null || x.Slot is < 3 or > 374)
            || cleared.Any(s => s is < 3 or > 374)
            || updates.Select(x => x.Slot).Distinct().Count() != updates.Count
            || cleared.Distinct().Count() != cleared.Count
            || updates.Any(x => cleared.Contains(x.Slot)))
        {
            throw new ProtocolException("110CN ordinary bag delta slot or capacity mismatch");
        }

        int totalCount = (gold.HasValue ? 1 : 0) + (coin.HasValue ? 1 : 0) + updates.Count + cleared.Count;
        var writer = new PacketWriter(3 + totalCount * ItemRowBytes)
            .U8(0)
            .U16(checked((ushort)totalCount));

        if (gold is { } goldAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(0, 0, Math.Min(goldAmount, (uint)int.MaxValue)));
        if (coin is { } coinAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(1, 1, coinAmount));
        foreach (var item in updates.OrderBy(x => x.Slot))
            writer.Raw(Client110AssetsPackets.ItemRow(item));
        foreach (ushort slot in cleared.Order())
            writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));

        return writer.Bytes();
    }
}
