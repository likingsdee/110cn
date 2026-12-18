using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110AdventureCollectionRequest(int Operation, int CollectionType, byte InventoryLocation, int Slot);

public static class Client110AdventureCollectionPackets
{
    public const ushort RequestOpcode = 2138;
    public const ushort NoticeOpcode = 2433;
    public const int RequestLogicalBytes = 26;
    public const int CardCollectionType = 0;
    public const int EquipCollectionType = 1;

    // Native 110CN C2138 (0x142a8a670, Xor32 bs=4B):
    // 26B logical (padded to 28B): 13B stack header + I32(op) + I32(collectionType) + U8(invenLocation) + I32(slot).
    public static Client110AdventureCollectionRequest ReadRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < RequestLogicalBytes || body.Length > 28)
            throw new ProtocolException($"Invalid 110CN C2138 adventure collection length: {body.Length}");
        if (body.Length > RequestLogicalBytes && body[RequestLogicalBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid 110CN C2138 padding bytes");
        int op = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4));
        int type = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17, 4));
        byte location = body[21];
        int slot = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(22, 4));
        return new(op, type, location, slot);
    }

    // Native 110CN ACK2138 (0x142a807e0):
    // Always reads 12B (3*I32) after the outer result header:
    //   Success: U8(1) + I32(resultCode=0) + I32(collectionType) + U32(itemId)
    //   Failure: U8(0) + U16(error) + I32(1) + I32(2) + I32(0)
    public static byte[] Ack(int resultCode, int collectionType, uint itemId)
        => new PacketWriter(13)
            .U8(1)
            .I32(resultCode)
            .I32(collectionType)
            .U32(itemId)
            .Bytes();

    public static byte[] Reject(ushort error = 3)
        => new PacketWriter(15)
            .U8(0)
            .U16(error)
            .I32(1)
            .I32(2)
            .I32(0)
            .Bytes();

    // Native 110CN N2433 (0x142a88460, Khazad bs=8B):
    // I32(collectionType) + U32(registeredItems.Count) + N*U32(itemId) + U32(completedGroups.Count) + M*U32(groupId).
    public static byte[] Notice(int collectionType, IReadOnlyList<uint> registeredItems, IReadOnlyList<uint> completedGroups)
    {
        var writer = new PacketWriter(checked(12 + (registeredItems.Count + completedGroups.Count) * 4));
        writer.I32(collectionType);
        writer.U32(checked((uint)registeredItems.Count));
        foreach (uint item in registeredItems)
            writer.U32(item);
        writer.U32(checked((uint)completedGroups.Count));
        foreach (uint group in completedGroups)
            writer.U32(group);
        return writer.Bytes();
    }
}
