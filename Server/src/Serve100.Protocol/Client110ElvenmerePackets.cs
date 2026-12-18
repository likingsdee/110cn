using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110ElvenmereTeleportRequest(uint Mode, uint TargetMapId, uint BattleGroupType);

/// <summary>
/// 110CN 艾尔文泪湖（Elvenmere, Gate 163 / Dungeon 100003126）专属协议编解码：
/// - N2201 (slot=3 Twofish256 bs=16B, RVA 0xeb5750 -> 0xebd3b0): 固定 203B
///   body[0]=startFloor(本周首次入场选择的起始层 1/36/61/86 或 0), body[1]=weeklyClearFloor(0..100),
///   body[2]=currentFloor(0=等候室初始, 1..100=当前战斗层, 0xFF=服务端宣告结束/撤退切入结算 state=2)
/// - N2202 (slot=4 Aes128Ecb bs=16B, RVA 0x3fc1da0): 26B = U8(count=1) + 25B 假人怪信息 (109014526 清层 / 109014527 通关)
/// - C2014 (slot=12 Noekeon bs=16B, RVA 0xebb1f0 / 0xebd59a): 固定 25B (mode=0 走传送门进首层/下一层; mode=1 结算回等候室)
/// - ACK2014 (RVA 0xeb5140 -> 0xebe8a0): 固定 6B
/// </summary>
public static class Client110ElvenmerePackets
{
    public const ushort InfoNoticeOpcode = 2201;
    public const ushort UnassignMonsterAddNoticeOpcode = 2202;
    public const ushort TeleportMapOpcode = 2014;
    public const int InfoNoticeBytes = 203;
    public const int UnassignMonsterAddBytes = 26;
    public const int TeleportMapRequestBytes = 25;

    /// <summary>等候室初始态（不会触发 0xebd553 结束结算分支）。</summary>
    public const byte WaitingRoomFloor = 0;

    /// <summary>服务端宣告本局挑战结束，触发客户端 0xebd553 切 state=2、发 C2014(mode=1) 回等候室弹结算窗 0x214。</summary>
    public const byte ChallengeEndFloor = 0xFF;

    /// <summary>C2014 mode=0：玩家走近传送门主动请求进入首层/下一战斗层。</summary>
    public const uint TeleportModeAdvance = 0;

    /// <summary>C2014 mode=1：客户端收到 N2201(0xFF) 切 state=2 后发出的回等候室结算请求。</summary>
    public const uint TeleportModeReturnWaitingRoom = 1;

    public static byte[] InfoNotice(
        byte startFloor,
        byte weeklyClearFloor,
        byte currentFloor,
        ReadOnlySpan<byte> weeklyRewards,
        ReadOnlySpan<byte> seasonRewards)
    {
        byte[] body = new byte[InfoNoticeBytes];
        body[0] = Math.Min(startFloor, (byte)100);
        body[1] = Math.Min(weeklyClearFloor, (byte)100);
        body[2] = currentFloor == ChallengeEndFloor ? ChallengeEndFloor : Math.Min(currentFloor, (byte)100);
        weeklyRewards[..Math.Min(weeklyRewards.Length, 100)].CopyTo(body.AsSpan(3, 100));
        seasonRewards[..Math.Min(seasonRewards.Length, 100)].CopyTo(body.AsSpan(103, 100));
        return body;
    }

    /// <summary>
    /// 编码 N2202 (ENUM_NOTIPACKET_UNASSIGN_MONSTER_ADD, RVA 0x3fc1da0)：
    /// 1B count(1) + 25B 结构体：+0x00 U16(0xFFFF) + +0x02 U32(actorKey) + +0x06 U32(monsterId)
    /// + +0x0a 3*U8(0) + +0x0d U32(100) + +0x11 U64(0xFFFFFFFFFFFFFFFF)。
    /// </summary>
    public static byte[] UnassignMonsterAdd(uint actorKey, uint monsterId)
        => new PacketWriter(UnassignMonsterAddBytes)
            .U8(1)
            .U16(ushort.MaxValue)
            .U32(actorKey)
            .U32(monsterId)
            .U8(0).U8(0).U8(0)
            .U32(100u)
            .U64(ulong.MaxValue)
            .Bytes();

    public static Client110ElvenmereTeleportRequest ReadTeleportRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < TeleportMapRequestBytes)
            throw new ProtocolException($"110CN Elvenmere C2014 requires {TeleportMapRequestBytes} bytes");
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(13, 4));
        uint targetMapId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17, 4));
        uint battleGroupType = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(21, 4));
        return new(mode, targetMapId, battleGroupType);
    }

    public static byte[] TeleportAccepted() => [1, 0, 0, 0, 0, 0];

    public static byte[] TeleportRejected(uint errorCode = 1)
    {
        byte[] body = new byte[6];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), errorCode == 0 ? 1u : errorCode);
        body[5] = 0;
        return body;
    }
}
