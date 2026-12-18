using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110ItemLockRequest(byte List, ushort Slot);
public readonly record struct Client110ItemLockEntry(byte List, ushort Slot, byte State, uint UnlockUnix = 0);
public readonly record struct Client110DropItemRequest(ushort X, ushort Y, byte List, ushort Slot, uint Count);
public readonly record struct Client110UseLimitCubeRequest(ushort SourceSlot, uint SourceTemplateId, ushort TargetSlot, byte Flag);

/// <summary>
/// 110CN 物品安全锁（C267/C268/C269 + N251/N252）、拖出丢弃（C47）与限次合成魔盒（C338）协议编解码。
/// 全部字节布局经脱壳 110CN DNF.exe 反汇编与云服 frames.jsonl 明文帧双重实证。
/// </summary>
public static class Client110ItemLockPackets
{
    public const ushort DropItemOpcode = 47;          // 0x2f, Skipjack bs=8B, C2S 11B
    public const int DropItemRequestBytes = 11;       // U16(x)+U16(y)+U8(list)+U16(slot)+U32(count)

    public const ushort ItemLockOpcode = 267;         // 0x10b, Cast5 bs=8B, C2S 3B
    public const ushort ItemUnlockOpcode = 268;       // 0x10c, RC6 bs=16B, C2S 3B
    public const ushort ItemUnlockCancelOpcode = 269; // 0x10d, Twofish bs=16B, C2S 3B
    public const int RequestBytes = 3;                // U8(list)+U16(slot)

    public const ushort ItemLockListNoticeOpcode = 251; // 0xfb, N251 (0x3fde700)
    public const ushort ItemUnlockNoticeOpcode = 252;   // 0xfc, N252 (0x3fde7d0)

    public const ushort UseLimitCubeOpcode = 338;       // 0x152, RC6 bs=16B, C2S 9B
    public const int UseLimitCubeRequestBytes = 9;      // U16(srcSlot)+U32(srcTemplate)+U16(dstSlot)+U8(flag)

    // C267/C268/C269 (0x1452590fb..0x145259128): U8(list) + U16(slot) = 3B
    public static Client110ItemLockRequest ReadLockRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != RequestBytes)
            throw new ProtocolException("110CN item lock request requires 3 bytes");
        return new Client110ItemLockRequest(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body[1..3]));
    }

    // ACK267 (0x3f95160): success 4B = U8(1)+U8(list)+U16(slot); fail 3B = U8(0)+U16(err)
    public static byte[] LockAccepted4(byte list, ushort slot)
        => new PacketWriter(4).U8(1).U8(list).U16(slot).Bytes();

    public static byte[] LockRejected3(ushort errorCode = 0x11)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // ACK268 (0x3f95260): success 8B = U8(1)+U8(list)+U16(slot)+U32(unlockUnix);
    // FAIL 7B (非对称红线: 0x143f952fb 失败分支必读 U32!) = U8(0)+U16(err)+U32(param)
    public static byte[] UnlockAccepted8(byte list, ushort slot, uint unlockUnix)
        => new PacketWriter(8).U8(1).U8(list).U16(slot).U32(unlockUnix).Bytes();

    public static byte[] UnlockRejected7(ushort errorCode = 0x11, uint param = 0)
        => new PacketWriter(7).U8(0).U16(errorCode).U32(param).Bytes();

    // ACK269 (0x3f953c0): success 4B = U8(1)+U8(list)+U16(slot); fail 3B = U8(0)+U16(err)
    public static byte[] UnlockCancelAccepted4(byte list, ushort slot)
        => new PacketWriter(4).U8(1).U8(list).U16(slot).Bytes();

    public static byte[] UnlockCancelRejected3(ushort errorCode = 0x11)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // N251 (0x3fde700): U16(count) + count * [U8(list) + U16(slot) + U8(state:1=locked/2=unlocking) + (if state==2: U32(unlockUnix))]
    public static byte[] ItemLockListNotice(IReadOnlyList<Client110ItemLockEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int cap = 2 + entries.Count * 8;
        var writer = new PacketWriter(cap).U16(checked((ushort)entries.Count));
        foreach (var entry in entries)
        {
            writer.U8(entry.List).U16(entry.Slot).U8(entry.State);
            if (entry.State == 2)
                writer.U32(entry.UnlockUnix);
        }
        return writer.Bytes();
    }

    // N252 (0x3fde7d0): U8(list) + U16(slot) = 3B
    public static byte[] ItemUnlockNotice(byte list, ushort slot)
        => new PacketWriter(3).U8(list).U16(slot).Bytes();

    // C47 (frames.jsonl 实证): U16(x) + U16(y) + U8(list) + U16(slot) + U32(count) = 11B
    public static Client110DropItemRequest ReadDropItem(ReadOnlySpan<byte> body)
    {
        if (body.Length != DropItemRequestBytes)
            throw new ProtocolException("110CN drop item request requires 11 bytes");
        return new Client110DropItemRequest(
            BinaryPrimitives.ReadUInt16LittleEndian(body[0..2]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[2..4]),
            body[4],
            BinaryPrimitives.ReadUInt16LittleEndian(body[5..7]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[7..11]));
    }

    // ACK47 (0x3f7d000): success 8B = U8(1)+U8(list)+U16(slot)+U32(count); fail 3B = U8(0)+U16(err)
    public static byte[] DropItemAccepted8(byte list, ushort slot, uint count)
        => new PacketWriter(8).U8(1).U8(list).U16(slot).U32(count).Bytes();

    public static byte[] DropItemRejected3(ushort errorCode = 0x11)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // C338 (0x546c420 + frames.jsonl 实证): U16(sourceSlot) + U32(sourceTemplateId) + U16(targetSlot) + U8(flag) = 9B
    public static Client110UseLimitCubeRequest ReadUseLimitCube(ReadOnlySpan<byte> body)
    {
        if (body.Length != UseLimitCubeRequestBytes)
            throw new ProtocolException("110CN limit cube request requires 9 bytes");
        return new Client110UseLimitCubeRequest(
            BinaryPrimitives.ReadUInt16LittleEndian(body[0..2]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[2..6]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[6..8]),
            body[8]);
    }

    // ACK338 (0x3fa6d40): fail 3B = U8(0)+U16(err)
    public static byte[] UseLimitCubeRejected3(ushort errorCode = 0x16)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();
}
