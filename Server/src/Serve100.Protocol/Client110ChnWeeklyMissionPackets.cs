using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public readonly record struct Client110ChnWeeklyMissionRequest(
    byte RequestType,
    int Category,
    int Mission0,
    int Mission1,
    int Mission2,
    int Mission3)
{
    public int[] MissionIds => [Mission0, Mission1, Mission2, Mission3];
}

public readonly record struct Client110ChnWeeklyMissionSlotWire(
    ushort MissionId,
    ushort Progress,
    bool IsCleared);

public readonly record struct Client110ChnWeeklyMissionParticipantWire(
    byte ServerGroup,
    string CharacterName);

public readonly record struct Client110ChnWeeklyMissionNoticeWire(
    bool IsSelected,
    bool IsRewarded,
    int Category,
    Client110ChnWeeklyMissionSlotWire[] Slots,
    Client110ChnWeeklyMissionParticipantWire[] Participants);

/// <summary>
/// 110CN 国服每周任务系统（EventId=2548 / 0x9F4, 图标 id=1215 / 0x4BF, Dialog 0x588）协议编解码：
/// - C1824 (0x720, slot 4 Aes128Ecb, bs=16B, 逻辑 34B / 加密对齐 48B):
///   +0x00..+0x0C (13B 栈头), +0x0D U8 reqType (1=选定阶段与4个任务), +0x0E I32 category(1..5), +0x12..+0x21 4*I32 missionIds
///   (DNF.exe 0x17571b0 -> 0x1746310)
/// - ACK1824 (0x720, 0x17459f0):
///   成功: U8(1) + U8(0) + I32(errorCode) 共 6B (errorCode=0 成功, 4=等级不足, 5=前置任务未完成)
///   失败: 3B Rejected (U8(0) + U16(error))
/// - N1956 (0x7A4, slot 10 Xor32, bs=4B, 固定 135B / 0x87):
///   +0x00 U8 isSelected, +0x01 U8 isRewarded, +0x02 I32 category, +0x06..+0x15 16B reserved(0),
///   +0x16..+0x29 4*(U16 missionId + U16 progress + U8 isCleared),
///   +0x2A..+0x2C 3*U8 serverGroup, +0x2D..+0x86 3*30B GBK 角色名零填充
///   (DNF.exe 0x1745c70 / 0x1754bf0 / 0x175ca27 / 0x175cc30 / 0x175d1c0)
/// - 领奖走 C680(EventId=2548) -> ACK680 (45B 成功 / 7B 失败) (DNF.exe 0x1754eaa..0x1754ed1)
/// </summary>
public static class Client110ChnWeeklyMissionPackets
{
    public const ushort EventId = 2548; // 0x09F4
    public const ushort CommandOpcode = 1824; // 0x0720
    public const ushort NoticeOpcode = 1956; // 0x07A4

    public const int RequestBytes = 34; // 0x22
    public const int MaxPaddedRequestBytes = 48; // 16B AES block alignment
    public const int NoticeBytes = 135; // 0x87
    public const int SlotCount = 4;
    public const int ParticipantSlotCount = 3;
    public const int ParticipantNameBytes = 30; // 0x1E

    public const int ErrorSuccess = 0;
    public const int ErrorLevelTooLow = 4;
    public const int ErrorOpenQuestIncomplete = 5;

    private static readonly Encoding GbkEncoding = CreateGbkEncoding();

    private static Encoding CreateGbkEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    }

    public static Client110ChnWeeklyMissionRequest ReadCommand1824(ReadOnlySpan<byte> body)
    {
        if (body.Length < RequestBytes || body.Length > MaxPaddedRequestBytes)
            throw new ProtocolException($"Invalid C1824 weekly mission request length: {body.Length}");

        // 13B client stack header (+0x00..+0x0C) is uninitialized padding in native C++ struct.
        byte reqType = body[0x0D];
        int category = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0x0E, 4));
        int m0 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0x12, 4));
        int m1 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0x16, 4));
        int m2 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0x1A, 4));
        int m3 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0x1E, 4));
        return new Client110ChnWeeklyMissionRequest(reqType, category, m0, m1, m2, m3);
    }

    /// <summary>
    /// ACK1824 (result=1 分支): DNF.exe 0x1745a07 读取 5B (U8 status + I32 errorCode)，含 Class1 首字节共 6B。
    /// </summary>
    public static byte[] Accepted1824(int errorCode = ErrorSuccess)
    {
        byte[] buf = new byte[6];
        buf[0] = 1;
        buf[1] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(2, 4), errorCode);
        return buf;
    }

    public static byte[] Rejected1824(ushort errorCode = 0)
        => Client110FestivalItemsPackets.Rejected3B(errorCode);

    public static byte[] Notice1956(Client110ChnWeeklyMissionNoticeWire wire)
    {
        byte[] buf = new byte[NoticeBytes];
        buf[0x00] = wire.IsSelected ? (byte)1 : (byte)0;
        buf[0x01] = wire.IsRewarded ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x02, 4), Math.Max(0, wire.Category));
        // +0x06..+0x15 (16B) reserved zeros

        if (wire.Slots is not null)
        {
            int slotLimit = Math.Min(SlotCount, wire.Slots.Length);
            for (int i = 0; i < slotLimit; i++)
            {
                int off = 0x16 + i * 5;
                var slot = wire.Slots[i];
                BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off, 2), slot.MissionId);
                BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 2, 2), slot.Progress);
                buf[off + 4] = slot.IsCleared ? (byte)1 : (byte)0;
            }
        }

        if (wire.Participants is not null)
        {
            int partLimit = Math.Min(ParticipantSlotCount, wire.Participants.Length);
            for (int i = 0; i < partLimit; i++)
            {
                var p = wire.Participants[i];
                if (string.IsNullOrWhiteSpace(p.CharacterName))
                    continue;
                buf[0x2A + i] = p.ServerGroup == 0 ? (byte)1 : p.ServerGroup;
                WriteFixedGbkCString(buf.AsSpan(0x2D + i * ParticipantNameBytes, ParticipantNameBytes), p.CharacterName);
            }
        }

        return buf;
    }

    private static void WriteFixedGbkCString(Span<byte> target, string value)
    {
        target.Clear();
        if (string.IsNullOrEmpty(value))
            return;
        byte[] encoded = GbkEncoding.GetBytes(value);
        int maxCopy = target.Length - 1; // keep trailing NUL terminator
        int copyLen = Math.Min(maxCopy, encoded.Length);
        // Avoid splitting a trailing GBK double-byte lead byte if truncated
        if (copyLen < encoded.Length && copyLen > 0)
        {
            int pos = 0;
            while (pos < copyLen)
            {
                if (encoded[pos] >= 0x81)
                {
                    if (pos + 1 >= copyLen)
                        break;
                    pos += 2;
                }
                else
                {
                    pos += 1;
                }
            }
            copyLen = pos;
        }
        encoded.AsSpan(0, copyLen).CopyTo(target);
    }
}
