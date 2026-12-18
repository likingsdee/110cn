using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110MonsterConversionRequest(byte Mode, int CollectionNo, int PieceNo, int Count);
public readonly record struct Client110MonsterUpgradeRequest(int CollectionNo);
public readonly record struct Client110MonsterGroupRewardRequest(int GroupNo, int RewardStep);

public readonly record struct Client110MonsterCollectionEntryWire(int CollectionNo, int Grade, IReadOnlyList<(int PieceNo, int Count)> Pieces);
public readonly record struct Client110MonsterGroupRewardWire(int GroupNo, IReadOnlyList<ushort> ClaimedSteps);
public readonly record struct Client110MonsterPieceDeltaWire(int CollectionNo, int PieceNo, int DeltaCount, byte SourceType, ushort ExtraFlags = 0);

public static class Client110MonsterCollectionPackets
{
    public const ushort ConversionOpcode = 2021;
    public const ushort UpgradeOpcode = 2022;
    public const ushort GroupRewardOpcode = 2023;

    public const ushort InfoNoticeOpcode = 2208;
    public const ushort UpdateInfoNoticeOpcode = 2209;
    public const ushort GroupRewardInfoNoticeOpcode = 2210;
    public const ushort UpdateGroupRewardInfoNoticeOpcode = 2211;
    public const ushort UpdatePieceDataNoticeOpcode = 2212;
    public const ushort FailedGetPieceNoticeOpcode = 2213;

    public const int ConversionRequestBytes = 13;
    public const int UpgradeRequestBytes = 4;
    public const int GroupRewardRequestBytes = 8;

    public const byte ConversionModeRefine = 1;
    public const byte ConversionModeDecompose = 2;

    public const byte ConversionResultFailed = 1;
    public const byte ConversionResultSuccess = 2;
    public const byte ConversionResultGreatSuccess = 3;
    public const byte ConversionResultSuperSuccess = 4;

    public const byte PieceSourceRefine = 1;
    public const byte PieceSourceDecompose = 2;
    public const byte PieceSourceAcquire = 3;

    // Native 110CN C2021 (0x140f79d90, slot=5 bs=8): U8(mode) + I32(collectionNo) + I32(pieceNo) + I32(count) = 13B.
    public static Client110MonsterConversionRequest ReadConversion(ReadOnlySpan<byte> body)
    {
        if (body.Length < ConversionRequestBytes || body.Length > 16)
            throw new ProtocolException($"Invalid 110CN C2021 monster collection conversion length: {body.Length}");
        if (body.Length > ConversionRequestBytes && body[ConversionRequestBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid 110CN C2021 padding bytes");
        return new(
            body[0],
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9, 4)));
    }

    // Native 110CN C2022 (0x140f79e90, slot=6 bs=8): I32(collectionNo) = 4B.
    public static Client110MonsterUpgradeRequest ReadUpgrade(ReadOnlySpan<byte> body)
    {
        if (body.Length < UpgradeRequestBytes || body.Length > 8)
            throw new ProtocolException($"Invalid 110CN C2022 monster collection upgrade length: {body.Length}");
        if (body.Length > UpgradeRequestBytes && body[UpgradeRequestBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid 110CN C2022 padding bytes");
        return new(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4)));
    }

    // Native 110CN C2023 (0x140f79e30, slot=7 bs=8): I32(groupNo) + I32(rewardStep) = 8B.
    public static Client110MonsterGroupRewardRequest ReadGroupReward(ReadOnlySpan<byte> body)
    {
        if (body.Length != GroupRewardRequestBytes)
            throw new ProtocolException($"Invalid 110CN C2023 monster collection group reward length: {body.Length}");
        return new(
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4)));
    }

    // Native 110CN ACK2021 (0x140f782d0): success U8(1) + U8(resultFlag); failure U8(0) + U16(error).
    public static byte[] ConversionAck(byte resultFlag) => [1, resultFlag];
    public static byte[] SimpleAck() => [1];
    public static byte[] Reject(ushort error = 3) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native 110CN N2208 (0x140f78620):
    // U32(count) + [I32(collectionNo) + I32(grade) + U32(pieceCount) + [I32(pieceNo) + I32(qty)]...]...
    public static byte[] InfoNotice(IReadOnlyList<Client110MonsterCollectionEntryWire> entries)
    {
        int size = 4;
        foreach (var e in entries)
            size = checked(size + 12 + e.Pieces.Count * 8);
        var w = new PacketWriter(size);
        w.U32(checked((uint)entries.Count));
        foreach (var e in entries)
        {
            w.I32(e.CollectionNo);
            w.I32(e.Grade);
            w.U32(checked((uint)e.Pieces.Count));
            foreach (var (pieceNo, qty) in e.Pieces)
            {
                w.I32(pieceNo);
                w.I32(qty);
            }
        }
        return w.Bytes();
    }

    // Native 110CN N2209 (0x140f78bd0):
    // I32(collectionNo) + I32(grade) + U32(pieceCount) + [I32(pieceNo) + I32(qty)]...
    public static byte[] UpdateInfoNotice(Client110MonsterCollectionEntryWire entry)
    {
        var w = new PacketWriter(checked(12 + entry.Pieces.Count * 8));
        w.I32(entry.CollectionNo);
        w.I32(entry.Grade);
        w.U32(checked((uint)entry.Pieces.Count));
        foreach (var (pieceNo, qty) in entry.Pieces)
        {
            w.I32(pieceNo);
            w.I32(qty);
        }
        return w.Bytes();
    }

    // Native 110CN N2210 (0x140f78470):
    // U32(groupCount) + [I32(groupNo) + U16(stepCount) + U16(step)...]...
    public static byte[] GroupRewardInfoNotice(IReadOnlyList<Client110MonsterGroupRewardWire> groups)
    {
        int size = 4;
        foreach (var g in groups)
            size = checked(size + 6 + g.ClaimedSteps.Count * 2);
        var w = new PacketWriter(size);
        w.U32(checked((uint)groups.Count));
        foreach (var g in groups)
        {
            w.I32(g.GroupNo);
            w.U16(checked((ushort)g.ClaimedSteps.Count));
            foreach (ushort step in g.ClaimedSteps)
                w.U16(step);
        }
        return w.Bytes();
    }

    // Native 110CN N2211 (0x140f78a50):
    // I32(groupNo) + U16(stepCount) + U16(step)...
    public static byte[] UpdateGroupRewardInfoNotice(Client110MonsterGroupRewardWire group)
    {
        var w = new PacketWriter(checked(6 + group.ClaimedSteps.Count * 2));
        w.I32(group.GroupNo);
        w.U16(checked((ushort)group.ClaimedSteps.Count));
        foreach (ushort step in group.ClaimedSteps)
            w.U16(step);
        return w.Bytes();
    }

    // Native 110CN N2212 (0x140f78f00):
    // U32(entryCount) + N * 15B(I32 collectionNo + I32 pieceNo + I32 deltaCount + U8 sourceType + U16 extraFlags) + I32(returnedCount).
    public static byte[] UpdatePieceDataNotice(IReadOnlyList<Client110MonsterPieceDeltaWire> deltas, int returnedCount = 0)
    {
        var w = new PacketWriter(checked(8 + deltas.Count * 15));
        w.U32(checked((uint)deltas.Count));
        foreach (var d in deltas)
        {
            w.I32(d.CollectionNo);
            w.I32(d.PieceNo);
            w.I32(d.DeltaCount);
            w.U8(d.SourceType);
            w.U16(d.ExtraFlags);
        }
        w.I32(returnedCount);
        return w.Bytes();
    }

    // Native 110CN N2213 (0x140f78380): I32(pieceNo) + I32(failedCount) = 8B.
    public static byte[] FailedGetPieceNotice(int pieceNo, int failedCount)
        => new PacketWriter(8).I32(pieceNo).I32(failedCount).Bytes();
}

public readonly record struct Client110ItemDictionaryBookmarkRequest(byte Operation, byte Category, uint ItemId, byte Flag);

public static class Client110ItemDictionaryBookmarkPackets
{
    public const ushort RequestOpcode = 2032;
    public const ushort ListNoticeOpcode = 2224;
    public const int RequestBytes = 7;

    public const byte OpAdd = 1;
    public const byte OpRemove = 2;
    public const byte OpQuery = 3;
    public const byte OpClearCategory = 4;

    // Native 110CN C2032 (0x1413f2940/0x1413f29c0/0x141581f40/0x140981a80, slot=2 bs=16):
    // U8(op) + U8(category) + U32(itemId) + U8(flag) = 7B.
    public static Client110ItemDictionaryBookmarkRequest ReadRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < RequestBytes || body.Length > 16)
            throw new ProtocolException($"Invalid 110CN C2032 item dictionary bookmark length: {body.Length}");
        if (body.Length > RequestBytes && body[RequestBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid 110CN C2032 padding bytes");
        return new(body[0], body[1], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4)), body[6]);
    }

    // Native 110CN N2224 (0x1444a10b0):
    // I32(categoryCount) + [I16(category) + I16(itemCount) + U32(itemId)...]...
    public static byte[] ListNotice(IReadOnlyList<(short Category, IReadOnlyList<uint> ItemIds)> categories)
    {
        int size = 4;
        foreach (var (_, items) in categories)
            size = checked(size + 4 + items.Count * 4);
        var w = new PacketWriter(size);
        w.I32(categories.Count);
        foreach (var (category, items) in categories)
        {
            w.U16(unchecked((ushort)category));
            w.U16(checked((ushort)items.Count));
            foreach (uint itemId in items)
                w.U32(itemId);
        }
        return w.Bytes();
    }
}
