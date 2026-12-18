using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct Client110NightmareSelectBuffRequest(sbyte BuffCardIndex);

public readonly record struct Client110NightmareResultRequest(
    ushort CounterRatePermille,
    int CounterSuccessCount,
    int CounterTotalCount,
    ushort ClearFloor,
    ulong TotalDamage);

public readonly record struct Client110NightmareGrowthPointRequest(
    int ActionType,
    int Slot0,
    int Slot1,
    int Slot2,
    int Slot3,
    int Slot4,
    int Slot5,
    int Slot6)
{
    public int[] ToSlotArray() => [Slot0, Slot1, Slot2, Slot3, Slot4, Slot5, Slot6];
}

public readonly record struct Client110NightmareInfoWire(
    short BestRank,
    int WeeklyDungeonId,
    int WeeklyGrowthEarned,
    int[] GrowthSlotPoints,
    int RemainGrowthPoint,
    int BestFloor,
    int BestElapsedSeconds,
    ushort BestCounterRatePermille,
    int BestScore);

public readonly record struct Client110NightmareResultWire(
    short Rank,
    int ClearFloor,
    int ElapsedSeconds,
    ushort CounterRatePermille,
    int BreakCount,
    int GainedGrowthPoint,
    byte IsNewRecord);

public readonly record struct Client110NightmareBookMissionWire(
    ushort MissionId,
    byte IsCompleted,
    byte IsRewarded,
    int Progress);

public readonly record struct Client110NightmareBookInfoWire(
    uint CardBitmask,
    ushort Step,
    int Exp,
    IReadOnlyList<Client110NightmareBookMissionWire> Missions);

/// <summary>
/// 110CN 噩梦回廊（倒塌的记忆图书馆）与收录噩梦之书（EventId=2692）原生协议编解码。
/// 全部字节布局均基于 110CN DNF.exe 实机映射反汇编核实。
/// </summary>
public static class Client110NightmareCloisterPackets
{
    public const ushort SelectBuffOpcode = 2093;   // slot=7 (HalfInitBlowfish, bs=8), expects ACK
    public const ushort FailOpcode = 2094;         // slot=8 (LittleEndianXtea, bs=8), expects ACK
    public const ushort ResultOpcode = 2095;       // slot=9 (TweakedAnubis, bs=16), expects ACK
    public const ushort GrowthPointOpcode = 2096;  // slot=10 (Xor32, bs=4), NO ACK

    public const ushort InfoNoticeOpcode = 2409;          // slot=1 (Cast5, bs=8), 56B
    public const ushort DungeonInfoNoticeOpcode = 2410;   // slot=2 (CustomByteKeyRc6, bs=16), 12B
    public const ushort DungeonResultNoticeOpcode = 2411; // slot=3 (Twofish256, bs=16), 21B
    public const ushort DungeonFailNoticeOpcode = 2412;   // slot=4 (Aes128Ecb, bs=16), 0B
    public const ushort BookInfoNoticeOpcode = 2413;      // slot=5 (Skipjack, bs=8), 111B

    public const int BookEventId = 2692; // 0xA84
    public const uint TownId = 181;
    public const int GrowthSlotCount = 7;
    public const int BookMissionCount = 12;

    public const int GrowthActionSave = 1;
    public const int GrowthActionReset = 2;

    private const int EmbeddedBaseHeaderBytes = 13;
    public const int SelectBuffLogicalBytes = 14;  // 13B header placeholder + I8 buffCardIndex
    public const int ResultLogicalBytes = 33;      // 13B header placeholder + 20B stats
    public const int GrowthPointLogicalBytes = 45; // 13B header placeholder + I32 action + 7*I32 slots

    // C2093 (0x140446780 / 0x14044d540): 14B (bs=8 -> 16B)
    public static Client110NightmareSelectBuffRequest ReadSelectBuff(ReadOnlySpan<byte> body)
    {
        if (body.Length < SelectBuffLogicalBytes || body.Length > 16)
            throw new ProtocolException($"Invalid 110CN C2093 nightmare cloister select buff length: {body.Length}");
        return new Client110NightmareSelectBuffRequest(unchecked((sbyte)body[EmbeddedBaseHeaderBytes]));
    }

    // C2094 (0x140446670): 0B (允许块加密对齐尾零)
    public static void ReadFail(ReadOnlySpan<byte> body)
    {
        if (body.Length > 8)
            throw new ProtocolException($"Invalid 110CN C2094 nightmare cloister fail length: {body.Length}");
    }

    // C2095 (0x140446730 / 0x14043f030): 33B (bs=16 -> 48B)
    public static Client110NightmareResultRequest ReadResult(ReadOnlySpan<byte> body)
    {
        if (body.Length < ResultLogicalBytes || body.Length > 48)
            throw new ProtocolException($"Invalid 110CN C2095 nightmare cloister result length: {body.Length}");
        int o = EmbeddedBaseHeaderBytes;
        return new Client110NightmareResultRequest(
            CounterRatePermille: BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(o, 2)),
            CounterSuccessCount: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 2, 4)),
            CounterTotalCount: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 6, 4)),
            ClearFloor: BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(o + 10, 2)),
            TotalDamage: BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(o + 12, 8)));
    }

    // C2096 (0x1404466e0 / 0x140439ce0 / 0x140439ed0): 45B (bs=4 -> 48B)
    public static Client110NightmareGrowthPointRequest ReadGrowthPoint(ReadOnlySpan<byte> body)
    {
        if (body.Length < GrowthPointLogicalBytes || body.Length > 48)
            throw new ProtocolException($"Invalid 110CN C2096 nightmare cloister growth point length: {body.Length}");
        int o = EmbeddedBaseHeaderBytes;
        int action = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o, 4));
        return new Client110NightmareGrowthPointRequest(
            ActionType: action,
            Slot0: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 4, 4)),
            Slot1: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 8, 4)),
            Slot2: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 12, 4)),
            Slot3: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 16, 4)),
            Slot4: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 20, 4)),
            Slot5: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 24, 4)),
            Slot6: BinaryPrimitives.ReadInt32LittleEndian(body.Slice(o + 28, 4)));
    }

    // ACK2093 (0x140446350 / 0x14043ff30): success = U8(1) + I32(reserved=0) + I8(buffCardIndex) = 6B
    public static byte[] SelectBuffAck(sbyte buffCardIndex, int reservedSlot = 0)
    {
        var w = new PacketWriter(6);
        w.U8(1);
        w.I32(reservedSlot);
        w.U8(unchecked((byte)buffCardIndex));
        return w.Bytes();
    }

    // ACK2094 (0x140446200) / ACK2095 (0x1404462b0): success = U8(1)
    public static byte[] SimpleAck() => [1];

    // ACK2093 / ACK2094 / ACK2095 failure: U8(0) + U16(error)
    public static byte[] Reject(ushort error = 3) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // N2409 (0x140446600 / 0x140440dd0): 56B (0x38)
    public static byte[] InfoNotice(in Client110NightmareInfoWire info)
    {
        var w = new PacketWriter(56);
        w.U16(unchecked((ushort)info.BestRank));
        w.I32(info.WeeklyDungeonId);
        w.I32(info.WeeklyGrowthEarned);
        for (int i = 0; i < GrowthSlotCount; i++)
        {
            int v = info.GrowthSlotPoints is not null && i < info.GrowthSlotPoints.Length ? info.GrowthSlotPoints[i] : 0;
            w.I32(v);
        }
        w.I32(info.RemainGrowthPoint);
        w.I32(info.BestFloor);
        w.I32(info.BestElapsedSeconds);
        w.U16(info.BestCounterRatePermille);
        w.I32(info.BestScore);
        return w.Bytes();
    }

    // N2410 (0x140446560 / 0x140440950): 12B (0x0C) = 9*I8 offerBuffCardIds(3 rounds x 3) + 3*I8 selectedBuffCardIds
    // 110CN DNF.exe 0x14043db8e..0x14043dbf0 从 mgr+0x288 + roundIdx*3 读取第 4/9/14 层候选卡，0x140440a0c 从 mgr+0x291 读取已选卡摘要。
    public static byte[] DungeonInfoNotice(ReadOnlySpan<sbyte> offerBuffCardIds, ReadOnlySpan<sbyte> selectedBuffCardIds)
    {
        var bytes = new byte[12];
        int offerLen = Math.Min(9, offerBuffCardIds.Length);
        for (int i = 0; i < offerLen; i++)
        {
            bytes[i] = unchecked((byte)offerBuffCardIds[i]);
        }
        int selLen = Math.Min(3, selectedBuffCardIds.Length);
        for (int i = 0; i < selLen; i++)
        {
            bytes[9 + i] = unchecked((byte)selectedBuffCardIds[i]);
        }
        return bytes;
    }

    // N2411 (0x1404465b0 / 0x140440c80 / 0x140449780): 21B (0x15)
    // 110CN 结算窗口 0xe5 (0x140449862) 将偏移 +12 (mgr+0x384) 渲染到“失序破坏成功次数”控件，而非总分。
    public static byte[] DungeonResultNotice(in Client110NightmareResultWire result)
    {
        var w = new PacketWriter(21);
        w.U16(unchecked((ushort)result.Rank));
        w.I32(result.ClearFloor);
        w.I32(result.ElapsedSeconds);
        w.U16(result.CounterRatePermille);
        w.I32(result.BreakCount);
        w.I32(result.GainedGrowthPoint);
        w.U8(result.IsNewRecord);
        return w.Bytes();
    }

    // N2412 (0x140446540 / 0x14043e4e0): 0B
    public static byte[] DungeonFailNotice() => [];

    // N2413 (0x14042b4e0 / 0x1404459de / 0x1404457c0): 111B (0x6F)
    public static byte[] BookInfoNotice(in Client110NightmareBookInfoWire info)
    {
        var w = new PacketWriter(111);
        w.U32(info.CardBitmask);
        w.U16(info.Step == 0 ? (ushort)1 : info.Step);
        w.I32(info.Exp);
        w.I32(0); // +0x0A..+0x0D reserved
        w.U8(0);  // +0x0E reserved
        for (int i = 0; i < BookMissionCount; i++)
        {
            if (info.Missions is not null && i < info.Missions.Count)
            {
                var m = info.Missions[i];
                w.U16(m.MissionId);
                w.U8(m.IsCompleted);
                w.U8(m.IsRewarded);
                w.I32(m.Progress);
            }
            else
            {
                w.U16((ushort)i);
                w.U8(0);
                w.U8(0);
                w.I32(0);
            }
        }
        return w.Bytes();
    }
}
