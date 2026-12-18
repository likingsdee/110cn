using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

// -----------------------------------------------------------------------------
// M2 原版「贵族机要」(Channel 80, Town 141, Gate 325) C2S / S2C 模型
// -----------------------------------------------------------------------------

/// <summary>12B 成员定位键 (u8 serverId + pad[3] + u32 mId + i32 characNo)。</summary>
public readonly record struct Client110NoblesseMemberKey(byte ServerId, uint MId, int CharacNo)
{
    public static Client110NoblesseMemberKey Empty => new(0, 0, -1);
    public bool IsValid => ServerId != 0 && CharacNo >= 0;
}

/// <summary>16B 战利品分配成员槽 (MemberKey12B + i32 rewardSlotCount)。</summary>
public readonly record struct Client110NoblesseRewardSlot(
    byte ServerId,
    uint MId,
    int CharacNo,
    int RewardSlotCount)
{
    public static Client110NoblesseRewardSlot Empty => new(0, 0, -1, 0);
}

/// <summary>40B (0x28) 棋盘格子同步项 (N2186)。</summary>
public readonly record struct Client110NoblesseAreaInfo(
    int AreaIndex,
    int NodeType,
    int ContentIndex,
    byte IsVisited,
    int SubParam,
    byte IsCleared,
    int BossHpRate,
    int ExpandHp0 = 1000000,
    int ExpandHp1 = 1000000,
    int ExpandHp2 = 1000000);

/// <summary>24B (0x18) 棋盘成员实时状态项 (N2187)。</summary>
public readonly record struct Client110NoblesseRoomMember(
    byte ServerId,
    uint MId,
    int CharacNo,
    int HpRate,
    int MpRate,
    byte IsDeadOrDisabled)
{
    public static Client110NoblesseRoomMember Empty => new(0, 0, -1, 0, 0, 1);
}

/// <summary>12B 棋盘全队 Buff 条目 (N2187)。</summary>
public readonly record struct Client110NoblesseBuffEntry(int BuffType, int BuffValue, int RemainCount);

/// <summary>N2191 单名成员背包/装备摘要块。</summary>
public sealed record Client110NoblesseMemberInventory(
    uint HeaderFlag = 0x11u,
    ushort HeaderSub = 0,
    ImmutableArray<(ushort SlotIndex, byte SlotState)> SlotFlags = default,
    ImmutableArray<byte[]> EquippedItems188 = default);

public sealed record Client110NoblesseSetTeamRequest(int TeamSlotIndex, ImmutableArray<Client110NoblesseMemberKey> Members);
public sealed record Client110NoblesseUpdateCharacsRequest(ImmutableArray<Client110NoblesseMemberKey> Members);
public sealed record Client110NoblesseSyncHpMpRequest(int SyncType, int TargetId, int HpRate, int MpRate);
public sealed record Client110NoblesseDivideRewardRequest(ImmutableArray<int> Assignments12);
public sealed record Client110NoblesseSyncExpandRequest(int AreaIndex, int ExpandHp0, int ExpandHp1, int ExpandHp2);

/// <summary>
/// 110CN M2 原版「贵族机要」(NoblesseCode，Channel 80, Town 141, Gate 325) 全套协议编解码器。
/// 全部 15 个 C2S (C1992..C2006) 与 8 个 S2C Notice (N2184..N2191) 均按 DNF.exe reg_fn 0x15d0bc0 反汇编 100% 对齐。
/// </summary>
public static class Client110NoblesseCodePackets
{
    public const int EmbeddedHeaderBytes = 13;
    public const int FullHpMpRate = 1_000_000;

    // C2S Opcodes (1992..2006)
    public const ushort SetTeamOpcode = 1992;
    public const ushort UpdateCharacsOpcode = 1993;
    public const ushort CreateRoomOpcode = 1994;
    public const ushort ChangeDifficultyOpcode = 1995;
    public const ushort StartOpcode = 1996;
    public const ushort RejoinOpcode = 1997;
    public const ushort MoveAreaOpcode = 1998;
    public const ushort SearchOpcode = 1999;
    public const ushort BehaviorOpcode = 2000;
    public const ushort SyncHpMpOpcode = 2001;
    public const ushort GiveUpOpcode = 2002;
    public const ushort MovieSkipOpcode = 2003;
    public const ushort DivideRewardOpcode = 2004;
    public const ushort SyncExpandOpcode = 2005;
    public const ushort RewardMemberInventoryOpcode = 2006;

    // S2C Notice Opcodes (N1382 冒险团出战小队绑定 + N2184..N2191 贵族机要专属)
    public const ushort SquadCharacterInfoNoticeOpcode = 1382; // 0x566 (DNF.exe 0x32c6bd0): 创建 ActiveSquadMap[0] 并绑定出战角色
    public const ushort UserDataNoticeOpcode = 2184;
    public const ushort RoomInfoNoticeOpcode = 2185;
    public const ushort RoomAreaInfoNoticeOpcode = 2186;
    public const ushort RoomMembersInfoNoticeOpcode = 2187;
    public const ushort DecreasedCoolTimeNoticeOpcode = 2188;
    public const ushort ResultDataNoticeOpcode = 2189;
    public const ushort DisconnectDataNoticeOpcode = 2190;
    public const ushort RewardMemberInventoryNoticeOpcode = 2191;

    // 10 个使用 0x591e710 WriteStruct（含 13B 栈头）的 C2S Wire 长度
    public const int C1992WireBytes = 65; // 13 + 52
    public const int C1993WireBytes = 61; // 13 + 48
    public const int C1994WireBytes = 17; // 13 + 4
    public const int C1995WireBytes = 17; // 13 + 4
    public const int C1998WireBytes = 17; // 13 + 4
    public const int C1999WireBytes = 17; // 13 + 4
    public const int C2000WireBytes = 17; // 13 + 4
    public const int C2001WireBytes = 29; // 13 + 16
    public const int C2004WireBytes = 61; // 13 + 48
    public const int C2005WireBytes = 29; // 13 + 16

    public const int N1382SoloBytes = 4;
    public const int N2185Bytes = 12;
    public const int N2188Bytes = 8;
    public const int N2189Bytes = 1;
    public const int N2190Bytes = 53;

    public static int? TryKnownC2SLength(ushort opcode, ReadOnlySpan<byte> body)
    {
        return opcode switch
        {
            SetTeamOpcode when body.Length >= C1992WireBytes => C1992WireBytes,
            UpdateCharacsOpcode when body.Length >= C1993WireBytes => C1993WireBytes,
            CreateRoomOpcode when body.Length >= C1994WireBytes => C1994WireBytes,
            ChangeDifficultyOpcode when body.Length >= C1995WireBytes => C1995WireBytes,
            MoveAreaOpcode when body.Length >= C1998WireBytes => C1998WireBytes,
            SearchOpcode when body.Length >= C1999WireBytes => C1999WireBytes,
            BehaviorOpcode when body.Length >= C2000WireBytes => C2000WireBytes,
            SyncHpMpOpcode when body.Length >= C2001WireBytes => C2001WireBytes,
            DivideRewardOpcode when body.Length >= C2004WireBytes => C2004WireBytes,
            SyncExpandOpcode when body.Length >= C2005WireBytes => C2005WireBytes,
            _ => null
        };
    }

    // -------------------------------------------------------------------------
    // C2S Readers
    // -------------------------------------------------------------------------

    private static ReadOnlySpan<byte> SliceStructPayload(ReadOnlySpan<byte> body, int payloadBytes, string label)
    {
        if (body.Length >= EmbeddedHeaderBytes + payloadBytes)
            return body.Slice(EmbeddedHeaderBytes, payloadBytes);
        if (body.Length >= payloadBytes)
            return body.Slice(0, payloadBytes);
        throw new ProtocolException($"110CN {label} requires at least {payloadBytes} payload bytes, got {body.Length}");
    }

    private static Client110NoblesseMemberKey ReadMemberKey(ReadOnlySpan<byte> span)
        => new(
            span[0],
            BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4)));

    public static Client110NoblesseSetTeamRequest ReadC1992(ReadOnlySpan<byte> body)
    {
        var p = SliceStructPayload(body, 52, "C1992 SET_NOBLESSE_CODE_TEAM");
        int slot = BinaryPrimitives.ReadInt32LittleEndian(p.Slice(0, 4));
        var members = ImmutableArray.CreateBuilder<Client110NoblesseMemberKey>(4);
        for (int i = 0; i < 4; i++)
            members.Add(ReadMemberKey(p.Slice(4 + i * 12, 12)));
        return new(slot, members.MoveToImmutable());
    }

    public static Client110NoblesseUpdateCharacsRequest ReadC1993(ReadOnlySpan<byte> body)
    {
        var p = SliceStructPayload(body, 48, "C1993 UPDATE_NOBLESSE_CODE_CHARACS");
        var members = ImmutableArray.CreateBuilder<Client110NoblesseMemberKey>(4);
        for (int i = 0; i < 4; i++)
            members.Add(ReadMemberKey(p.Slice(i * 12, 12)));
        return new(members.MoveToImmutable());
    }

    public static int ReadC1994Difficulty(ReadOnlySpan<byte> body)
        => BinaryPrimitives.ReadInt32LittleEndian(SliceStructPayload(body, 4, "C1994 NOBLESSE_CODE_CREATE"));

    public static int ReadC1995Difficulty(ReadOnlySpan<byte> body)
        => BinaryPrimitives.ReadInt32LittleEndian(SliceStructPayload(body, 4, "C1995 NOBLESSE_CODE_CHANGE_DIFFICULTY"));

    public static int ReadC1998TargetArea(ReadOnlySpan<byte> body)
        => BinaryPrimitives.ReadInt32LittleEndian(SliceStructPayload(body, 4, "C1998 NOBLESSE_CODE_MOVE_AREA"));

    public static int ReadC1999MemberIndex(ReadOnlySpan<byte> body)
        => BinaryPrimitives.ReadInt32LittleEndian(SliceStructPayload(body, 4, "C1999 NOBLESSE_CODE_SEARCH"));

    public static int ReadC2000MemberIndex(ReadOnlySpan<byte> body)
        => BinaryPrimitives.ReadInt32LittleEndian(SliceStructPayload(body, 4, "C2000 NOBLESSE_CODE_BEHAVIOR"));

    public static Client110NoblesseSyncHpMpRequest ReadC2001(ReadOnlySpan<byte> body)
    {
        var p = SliceStructPayload(body, 16, "C2001 NOBLESSE_CODE_SYNC_HP_MP");
        return new(
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(8, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(12, 4)));
    }

    public static Client110NoblesseDivideRewardRequest ReadC2004(ReadOnlySpan<byte> body)
    {
        var p = SliceStructPayload(body, 48, "C2004 NOBLESSE_CODE_DIVIDE_REWARD");
        var arr = ImmutableArray.CreateBuilder<int>(12);
        for (int i = 0; i < 12; i++)
            arr.Add(BinaryPrimitives.ReadInt32LittleEndian(p.Slice(i * 4, 4)));
        return new(arr.MoveToImmutable());
    }

    public static Client110NoblesseSyncExpandRequest ReadC2005(ReadOnlySpan<byte> body)
    {
        var p = SliceStructPayload(body, 16, "C2005 NOBLESSE_CODE_SYNC_EXPAND");
        return new(
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(8, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(p.Slice(12, 4)));
    }

    // -------------------------------------------------------------------------
    // S2C Class 1 ACK Encoders
    // -------------------------------------------------------------------------

    /// <summary>无额外载荷成功 ACK（适用于 1992..1998, 2001..2004, 2006）。</summary>
    public static byte[] AckEmptySuccess()
        => Client110LegionPreBakalPackets.WrapClass1AckSuccess([]);

    /// <summary>通用失败 ACK（无额外载荷，U8(0) + U16(errorCode)）。</summary>
    public static byte[] AckFailure(ushort errorCode)
        => Client110LegionPreBakalPackets.WrapClass1AckFailure(errorCode);

    /// <summary>ACK 1999 / ACK 2000 专属 12B 成功载荷：{i32 areaIndex, i32 eventId, i32 memberIndex}。</summary>
    public static byte[] AckAction12Success(int areaIndex, int eventId, int memberIndex)
    {
        var payload = new PacketWriter(12)
            .I32(areaIndex)
            .I32(eventId)
            .I32(memberIndex)
            .Bytes();
        return Client110LegionPreBakalPackets.WrapClass1AckSuccess(payload);
    }

    // -------------------------------------------------------------------------
    // S2C Notice Encoders (N2184..N2191)
    // -------------------------------------------------------------------------

    private static void WriteMemberKey(PacketWriter w, Client110NoblesseMemberKey m)
        => w.U8(m.ServerId).U8(0).U8(0).U8(0).U32(m.MId).I32(m.CharacNo);

    /// <summary>
    /// N2184 (0x888) USER_DATA：548B 固定头 (i32 selectedTeam + 10×4×12B teams + 4×16B rewardSlots)
    /// + i32 lootCount + lootCount × 188B ItemInfo。
    /// </summary>
    public static byte[] N2184UserData(
        int selectedTeamIndex,
        IReadOnlyList<Client110NoblesseMemberKey[]>? teams10,
        ReadOnlySpan<Client110NoblesseRewardSlot> rewardSlots4 = default,
        IReadOnlyList<byte[]>? lootItems188 = null)
    {
        int lootCount = lootItems188?.Count ?? 0;
        var w = new PacketWriter(552 + lootCount * Client110AssetsPackets.ItemRowBytes)
            .I32(selectedTeamIndex);

        for (int t = 0; t < 10; t++)
        {
            var team = teams10 is not null && t < teams10.Count ? teams10[t] : null;
            for (int s = 0; s < 4; s++)
            {
                var member = team is not null && s < team.Length ? team[s] : Client110NoblesseMemberKey.Empty;
                WriteMemberKey(w, member);
            }
        }

        for (int i = 0; i < 4; i++)
        {
            var slot = i < rewardSlots4.Length ? rewardSlots4[i] : Client110NoblesseRewardSlot.Empty;
            w.U8(slot.ServerId).U8(0).U8(0).U8(0).U32(slot.MId).I32(slot.CharacNo).I32(slot.RewardSlotCount);
        }

        w.I32(lootCount);
        if (lootItems188 is not null)
        {
            foreach (var item188 in lootItems188)
            {
                if (item188.Length != Client110AssetsPackets.ItemRowBytes)
                    throw new ProtocolException($"N2184 loot item must be exactly {Client110AssetsPackets.ItemRowBytes} bytes");
                w.Raw(item188);
            }
        }

        return w.Bytes();
    }

    /// <summary>N2185 (0x889) ROOM_INFO — 精确 12B: {i32 roomState(0..4), i32 difficulty(0..2/5), i32 timestamp}。</summary>
    public static byte[] N2185RoomInfo(int roomState, int difficulty, int timestamp)
        => new PacketWriter(N2185Bytes).I32(roomState).I32(difficulty).I32(timestamp).Bytes();

    /// <summary>N2186 (0x88A) ROOM_AREA_INFO — 8B + count × 40B。</summary>
    public static byte[] N2186RoomAreaInfo(int currentAreaIndex, IReadOnlyList<Client110NoblesseAreaInfo> areas)
    {
        var w = new PacketWriter(8 + areas.Count * 40)
            .I32(currentAreaIndex)
            .I32(areas.Count);
        foreach (var a in areas)
        {
            w.I32(a.AreaIndex)
             .I32(a.NodeType)
             .I32(a.ContentIndex)
             .U8(a.IsVisited).U8(0).U8(0).U8(0)
             .I32(a.SubParam)
             .U8(a.IsCleared).U8(0).U8(0).U8(0)
             .I32(a.BossHpRate)
             .I32(a.ExpandHp0)
             .I32(a.ExpandHp1)
             .I32(a.ExpandHp2);
        }
        return w.Bytes();
    }

    /// <summary>N2187 (0x88B) ROOM_MEMBERS_INFO — 96B (4×24B) + i32 buffCount + buffCount × 12B。</summary>
    public static byte[] N2187RoomMembersInfo(
        ReadOnlySpan<Client110NoblesseRoomMember> members4,
        IReadOnlyList<Client110NoblesseBuffEntry>? buffs = null)
    {
        int buffCount = buffs?.Count ?? 0;
        var w = new PacketWriter(100 + buffCount * 12);
        for (int i = 0; i < 4; i++)
        {
            var m = i < members4.Length ? members4[i] : Client110NoblesseRoomMember.Empty;
            w.U8(m.ServerId).U8(0).U8(0).U8(0)
             .U32(m.MId)
             .I32(m.CharacNo)
             .I32(m.HpRate)
             .I32(m.MpRate)
             .U8(m.IsDeadOrDisabled).U8(0).U8(0).U8(0);
        }
        w.I32(buffCount);
        if (buffs is not null)
        {
            foreach (var b in buffs)
                w.I32(b.BuffType).I32(b.BuffValue).I32(b.RemainCount);
        }
        return w.Bytes();
    }

    /// <summary>N2188 (0x88C) DECREASED_COOL_TIME — 精确 8B: {i32 memberIndex, i32 decreaseSeconds}。</summary>
    public static byte[] N2188DecreasedCoolTime(int memberIndex, int decreaseSeconds)
        => new PacketWriter(N2188Bytes).I32(memberIndex).I32(decreaseSeconds).Bytes();

    /// <summary>N2189 (0x88D) RESULT_DATA — 精确 1B (u8 isSuccess: 1=胜利, 0=失败；须在 N2185(state=2) 前下发)。</summary>
    public static byte[] N2189ResultData(bool isSuccess)
        => [isSuccess ? (byte)1 : (byte)0];

    /// <summary>N2190 (0x88E) DISCONNECT_DATA — 精确 53B (4×12B + u8 serverId + u32 channelNo)。</summary>
    public static byte[] N2190DisconnectData(
        ReadOnlySpan<Client110NoblesseMemberKey> members4,
        byte channelServerId,
        uint channelNo)
    {
        var w = new PacketWriter(N2190Bytes);
        for (int i = 0; i < 4; i++)
            WriteMemberKey(w, i < members4.Length ? members4[i] : Client110NoblesseMemberKey.Empty);
        return w.U8(channelServerId).U32(channelNo).Bytes();
    }

    /// <summary>
    /// N1382 (0x566) SQUAD_CHARACTER_INFO 单人出战绑定包 — 精确 4B: {u8 userCount=1, u16 userIndex, u8 apcCount=0}。
    /// 实证 (DNF.exe 0x32c6bd0)：客户端收到后调用 0x144a47dc0(user, 0, create=true) 创建 ActiveSquadMap[0]
    /// 并将当前角色的 CUserCharac 与场景实体绑定为第 0 号出战成员，使棋盘实例化 (0x15d7430)、点击移动 (0x15da1e0)
    /// 与节点交互 (0x15d6da0) 全部生效。
    /// </summary>
    public static byte[] N1382SquadSoloInfo(ushort userIndex)
        => new PacketWriter(N1382SoloBytes).U8(1).U16(userIndex).U8(0).Bytes();

    /// <summary>N2191 (0x88F) REWARD_MEMBER_INVENTORY — 变长领奖成员装备/背包摘要。</summary>
    public static byte[] N2191RewardMemberInventory(IReadOnlyList<Client110NoblesseMemberInventory> members)
    {
        int totalBytes = 4;
        foreach (var m in members)
        {
            int sCount = m.SlotFlags.IsDefault ? 0 : m.SlotFlags.Length;
            int iCount = m.EquippedItems188.IsDefault ? 0 : m.EquippedItems188.Length;
            totalBytes += 14 + sCount * 3 + iCount * Client110AssetsPackets.ItemRowBytes;
        }
        var w = new PacketWriter(totalBytes).I32(members.Count);
        foreach (var m in members)
        {
            w.U32(m.HeaderFlag).U16(m.HeaderSub);
            int slotCount = m.SlotFlags.IsDefault ? 0 : m.SlotFlags.Length;
            w.I32(slotCount);
            if (!m.SlotFlags.IsDefault)
            {
                foreach (var (slotIndex, slotState) in m.SlotFlags)
                    w.U16(slotIndex).U8(slotState);
            }
            int itemCount = m.EquippedItems188.IsDefault ? 0 : m.EquippedItems188.Length;
            w.I32(itemCount);
            if (!m.EquippedItems188.IsDefault)
            {
                foreach (var item188 in m.EquippedItems188)
                {
                    if (item188.Length != Client110AssetsPackets.ItemRowBytes)
                        throw new ProtocolException($"N2191 equipped item must be {Client110AssetsPackets.ItemRowBytes} bytes");
                    w.Raw(item188);
                }
            }
        }
        return w.Bytes();
    }
}
