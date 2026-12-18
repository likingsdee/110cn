namespace Serve100.Protocol;

public sealed record Client110DnlBuildingWireRow(
    uint BuildingId,
    uint PosX,
    uint PosY,
    uint Level,
    uint Field10,
    uint Field14,
    byte IsStored);

public sealed record Client110DnlDecorationWireRow(uint DecoId, uint PosX, uint PosY, uint ExtraParam);

public sealed record Client110DnlPlotWireRow(byte PlotIndex, byte CropId, byte SubState);

/// <summary>
/// Native 110CN Dungeon & Life (魔界农场) build/layout packets verified against DNF.exe:
///   C1908 (0x148bff0, 1B) -> ACK1908 (0x147f430, 2B success / 3B fail)
///   C1921 (37B) -> ACK1921 (39B success / 3B fail) [codec in Client110PreferencePackets]
///   N2086 (0x145a1c0, 4B): farm gold
///   N2089 (0x147ff70, min 35B): complete farm appearance/buildings/decorations/removed-trees/plots snapshot
///   N2096 (0x145a4e0, 4B): farm play points
/// </summary>
public static class Client110DungeonAndLifePackets
{
    public const ushort RemoveTreeOpcode = 1908;
    public const ushort BuildOpcode = Client110PreferencePackets.DungeonAndLifeBuildOpcode;
    public const ushort GoldNoticeOpcode = 2086;
    public const ushort BuildInfoNoticeOpcode = 2089;
    public const ushort PlayPointNoticeOpcode = 2096;

    public const int RemoveTreeRequestBytes = 1;

    public static byte ReadRemoveTree(ReadOnlySpan<byte> body)
    {
        if (body.Length != RemoveTreeRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life remove-tree requires 1 byte");
        return body[0];
    }

    public static byte[] RemoveTreeAccepted(byte treeObjectId) => [1, treeObjectId];

    public static byte[] RemoveTreeRejected(ushort errorCode = 1)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    public static byte[] GoldNotice(uint farmGold) => new PacketWriter(4).U32(farmGold).Bytes();

    public static byte[] PlayPointNotice(uint playPoint) => new PacketWriter(4).U32(playPoint).Bytes();

    // Native N2089 (0x147ff70):
    //   Header 20B: U32(ownerOrReserved=0) + U32(farmScore) + U32(slot0) + U32(slot1) + U32(slot2)
    //   Buildings:  U32(count) + count * (6*U32 + U8 = 25B)
    //   Decos:      U32(count) + count * (5*U32 = 20B)
    //   RemovedTrees: U8(count) + count * U8
    //   Field:      U8(fieldLevel) + U8(plotCount) + plotCount * 3B
    //   Tail 4B:    U32(fieldAttr34)
    public static byte[] BuildInfoNotice(
        uint farmScore,
        uint slot0,
        uint slot1,
        uint slot2,
        IReadOnlyList<Client110DnlBuildingWireRow> buildings,
        IReadOnlyList<Client110DnlDecorationWireRow> decorations,
        IReadOnlyList<byte> removedTrees,
        byte fieldLevel,
        IReadOnlyList<Client110DnlPlotWireRow> plots,
        uint fieldAttr34)
    {
        int treeCount = Math.Min(removedTrees.Count, byte.MaxValue);
        int plotCount = Math.Min(plots.Count, byte.MaxValue);
        int estBytes = 35 + buildings.Count * 25 + decorations.Count * 20 + treeCount + plotCount * 3;
        var writer = new PacketWriter(estBytes)
            .U32(0)
            .U32(farmScore)
            .U32(slot0)
            .U32(slot1)
            .U32(slot2)
            .U32(checked((uint)buildings.Count));

        foreach (var b in buildings)
        {
            writer.U32(b.BuildingId)
                .U32(b.PosX)
                .U32(b.PosY)
                .U32(b.Level)
                .U32(b.Field10)
                .U32(b.Field14)
                .U8(b.IsStored);
        }

        writer.U32(checked((uint)decorations.Count));
        foreach (var d in decorations)
        {
            writer.U32(d.DecoId)
                .U32(d.PosX)
                .U32(d.PosY)
                .U32(d.ExtraParam)
                .U32(0); // unused 5th U32 consumed at 0x14800e0..0x148015f
        }

        writer.U8(checked((byte)treeCount));
        for (int i = 0; i < treeCount; i++)
            writer.U8(removedTrees[i]);

        writer.U8(fieldLevel)
            .U8(checked((byte)plotCount));
        for (int i = 0; i < plotCount; i++)
        {
            var p = plots[i];
            writer.U8(p.PlotIndex).U8(p.CropId).U8(p.SubState);
        }

        writer.U32(fieldAttr34);
        return writer.Bytes();
    }
}
